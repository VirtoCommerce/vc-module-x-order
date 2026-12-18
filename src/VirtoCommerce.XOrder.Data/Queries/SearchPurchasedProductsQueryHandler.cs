using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using MediatR;
using Microsoft.Extensions.Caching.Memory;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.MarketingModule.Core.Model.Promotions;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using static VirtoCommerce.XCatalog.Core.ModuleConstants;
using Price = VirtoCommerce.PricingModule.Core.Model.Price;
using PricelistAssignment = VirtoCommerce.PricingModule.Core.Model.PricelistAssignment;
using XOrderSettings = VirtoCommerce.XOrder.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Data.Queries;

public class SearchPurchasedProductsQueryHandler :
    IQueryHandler<SearchCustomerPurchasedProductsQuery, SearchPurchasedProductsResponse>,
    IQueryHandler<SearchOrganizationPurchasedProductsQuery, SearchPurchasedProductsResponse>
{
    private const int DefaultProductBatchSize = 100;
    private const int DefaultProductCacheExpirationMinutes = 1;
    private const double DefaultReorderDueRatio = 0.85;
    private const decimal DefaultPriceChangeThreshold = 0.005m;

    private static readonly string[] _requiredProductIncludeFields = ["price", "availabilityData.isActive"];

    private readonly IPurchasedProductLineService _purchasedProductLineService;
    private readonly IMediator _mediator;
    private readonly IStoreService _storeService;
    private readonly TimeProvider _timeProvider;
    private readonly IPlatformMemoryCache _platformMemoryCache;

    public SearchPurchasedProductsQueryHandler(
        IPurchasedProductLineService purchasedProductLineService,
        IMediator mediator,
        IStoreService storeService,
        TimeProvider timeProvider,
        IPlatformMemoryCache platformMemoryCache)
    {
        _purchasedProductLineService = purchasedProductLineService;
        _mediator = mediator;
        _storeService = storeService;
        _timeProvider = timeProvider;
        _platformMemoryCache = platformMemoryCache;
    }

    /// <summary>
    /// Catalog fields loaded for the stock and the brand. The price and the active flag are always loaded.
    /// </summary>
    protected virtual IList<string> ProductIncludeFields => ["availabilityData", "properties"];

    protected virtual int ProductBatchSize => DefaultProductBatchSize;

    /// <summary>
    /// How long the catalog products of a buyer's purchases are reused. Only price, price list assignment and promotion changes expire them sooner, so this bounds how old the stock and the product data can be.
    /// </summary>
    protected virtual TimeSpan ProductCacheExpiration => TimeSpan.FromMinutes(DefaultProductCacheExpirationMinutes);

    /// <summary>
    /// Share of the usual interval between orders after which a product counts as due for reorder.
    /// </summary>
    protected virtual double ReorderDueRatio => DefaultReorderDueRatio;

    /// <summary>
    /// Relative difference between the current price and the last price paid from which the price counts as changed.
    /// </summary>
    protected virtual decimal PriceChangeThreshold => DefaultPriceChangeThreshold;

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchCustomerPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductLinesRequest>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        // The authorization handler sets CustomerId, except for an Administrator, who is not checked: their own orders then.
        criteria.CustomerId = request.CustomerId ?? request.UserId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchOrganizationPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductLinesRequest>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    protected virtual async Task<SearchPurchasedProductsResponse> SearchAsync(SearchPurchasedProductsQuery request, PurchasedProductLinesRequest criteria, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(criteria.StoreId))
        {
            throw new ExecutionError("Store Id is required.") { Code = Constants.ValidationErrorCode };
        }

        if (string.IsNullOrEmpty(criteria.CustomerId) && string.IsNullOrEmpty(criteria.OrganizationId))
        {
            throw new ExecutionError("Organization Id is required.") { Code = Constants.ValidationErrorCode };
        }

        var lines = await _purchasedProductLineService.GetLinesAsync(criteria);

        if (!request.ProductIds.IsNullOrEmpty())
        {
            var productIds = request.ProductIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lines = lines.Where(x => productIds.Contains(x.ProductId)).ToList();
        }

        var products = GroupByProduct(lines);
        var store = await _storeService.GetByIdAsync(request.StoreId);

        await LoadCurrentProductsAsync(request, store, products, cancellationToken);

        var lowStockThreshold = GetLowStockThreshold(store);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var product in products)
        {
            EvaluateFlags(product, request, lowStockThreshold, now);
        }

        var found = products.Where(x => MatchesKeyword(x, request.Keyword)).ToList();
        var filtered = found.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var sorted = Sort(filtered, request.Sort).ToList();

        return new SearchPurchasedProductsResponse
        {
            TotalCount = sorted.Count,
            Results = sorted.Skip(request.Skip).Take(request.Take).ToList(),
            QuickFilters = GetQuickFilters(found),
        };
    }

    protected virtual IList<ExpPurchasedProduct> GroupByProduct(IEnumerable<PurchasedProductLine> lines)
    {
        var result = new List<ExpPurchasedProduct>();

        foreach (var group in lines.Where(x => !string.IsNullOrEmpty(x.ProductId)).GroupBy(x => x.ProductId, StringComparer.OrdinalIgnoreCase))
        {
            var allLines = group
                .OrderByDescending(x => x.OrderDate)
                .ThenByDescending(x => x.OrderNumber)
                .ThenByDescending(x => x.Quantity)
                .ToList();

            var countedLines = allLines.Where(x => !x.IsCancelled).ToList();

            // Bought only in cancelled orders or lines: not a purchased product.
            if (countedLines.Count == 0)
            {
                continue;
            }

            var lastLine = countedLines[0];

            var product = AbstractTypeFactory<ExpPurchasedProduct>.TryCreateInstance();
            product.ProductId = lastLine.ProductId;
            product.Name = lastLine.Name;
            product.Sku = lastLine.Sku;
            product.ImageUrl = lastLine.ImageUrl;
            product.CatalogId = lastLine.CatalogId;
            product.CategoryId = lastLine.CategoryId;
            product.OrdersCount = countedLines.Select(x => x.OrderId).Distinct().Count();
            product.Quantity = countedLines.Sum(x => x.Quantity);
            product.LastOrderedDate = lastLine.OrderDate;
            product.LastLine = lastLine;
            product.LastQuantity = countedLines.Where(x => x.OrderId == lastLine.OrderId).Sum(x => x.Quantity);
            product.ReorderIntervalDays = GetReorderIntervalDays(countedLines);
            product.Lines = allLines;

            result.Add(product);
        }

        return result;
    }

    protected virtual int? GetReorderIntervalDays(IList<PurchasedProductLine> countedLines)
    {
        var orderDays = countedLines
            .Select(x => x.OrderDate.Date)
            .Distinct()
            .OrderByDescending(x => x)
            .ToList();

        if (orderDays.Count < 2)
        {
            return null;
        }

        var averageDays = orderDays
            .Zip(orderDays.Skip(1), (newer, older) => (newer - older).TotalDays)
            .Average();

        return Math.Max(1, (int)Math.Round(averageDays, MidpointRounding.AwayFromZero));
    }

    protected virtual async Task LoadCurrentProductsAsync(SearchPurchasedProductsQuery request, Store store, IList<ExpPurchasedProduct> products, CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return;
        }

        var productsById = products.ToDictionary(x => x.ProductId, StringComparer.OrdinalIgnoreCase);
        var productIds = productsById.Keys.Order(StringComparer.OrdinalIgnoreCase).ToList();

        foreach (var expProduct in await GetCurrentProductsAsync(request, store, productIds, cancellationToken))
        {
            if (productsById.TryGetValue(expProduct.Id, out var product))
            {
                product.Product = expProduct;
            }
        }
    }

    /// <summary>
    /// The products are cached and shared with later requests, so they must not be changed.
    /// </summary>
    protected virtual async Task<IList<ExpProduct>> GetCurrentProductsAsync(SearchPurchasedProductsQuery request, Store store, IList<string> productIds, CancellationToken cancellationToken)
    {
        var cacheKey = GetCurrentProductsCacheKey(request, store, productIds);

        return await _platformMemoryCache.GetOrCreateExclusiveAsync(cacheKey, async options =>
        {
            ConfigureCurrentProductsCache(options);

            return await LoadCurrentProductsNoCacheAsync(request, store, productIds, cancellationToken);
        });
    }

    /// <summary>
    /// Hashes the catalog query that loads all the products, so the key covers every input of the load.
    /// </summary>
    protected virtual string GetCurrentProductsCacheKey(SearchPurchasedProductsQuery request, Store store, IList<string> productIds)
    {
        return CacheKey.With(GetType(), nameof(GetCurrentProductsAsync), CreateLoadProductsQuery(request, store, productIds).GetJsonSha256Hex());
    }

    protected virtual void ConfigureCurrentProductsCache(MemoryCacheEntryOptions options)
    {
        options.AddExpirationToken(GenericCachingRegion<Price>.CreateChangeToken());
        options.AddExpirationToken(GenericCachingRegion<PricelistAssignment>.CreateChangeToken());
        options.AddExpirationToken(GenericSearchCachingRegion<Promotion>.CreateChangeToken());
        options.AbsoluteExpirationRelativeToNow = ShorterOf(options.AbsoluteExpirationRelativeToNow, ProductCacheExpiration);
        options.SlidingExpiration = null;
    }

    protected virtual async Task<IList<ExpProduct>> LoadCurrentProductsNoCacheAsync(SearchPurchasedProductsQuery request, Store store, IList<string> productIds, CancellationToken cancellationToken)
    {
        var result = new List<ExpProduct>();

        foreach (var batch in productIds.Chunk(ProductBatchSize))
        {
            var response = await _mediator.Send(CreateLoadProductsQuery(request, store, batch), cancellationToken);

            // Loading by id, unlike a catalog search, also returns inactive products, which are no longer sold.
            result.AddRange((response.Products ?? []).Where(x => x.IndexedProduct?.IsActive == true));
        }

        return result;
    }

    protected virtual LoadProductsQuery CreateLoadProductsQuery(SearchPurchasedProductsQuery request, Store store, IList<string> productIds)
    {
        var query = AbstractTypeFactory<LoadProductsQuery>.TryCreateInstance();
        query.ObjectIds = productIds;
        query.StoreId = request.StoreId;
        query.UserId = request.UserId;
        query.OrganizationId = request.OrganizationId;
        // Without a currency the price evaluator returns prices in every currency.
        query.CurrencyCode = request.CurrencyCode ?? store?.DefaultCurrency;
        query.CultureName = request.CultureName;
        query.IncludeFields = _requiredProductIncludeFields.Union(ProductIncludeFields).ToList();

        return query;
    }

    protected virtual int GetLowStockThreshold(Store store)
    {
        return store?.Settings.GetValue<int>(XOrderSettings.PurchasedProductsLowStockThreshold)
            ?? Convert.ToInt32(XOrderSettings.PurchasedProductsLowStockThreshold.DefaultValue);
    }

    protected virtual void EvaluateFlags(ExpPurchasedProduct product, SearchPurchasedProductsQuery request, int lowStockThreshold, DateTime now)
    {
        var expProduct = product.Product;

        product.BrandName = GetBrandName(expProduct);
        product.AvailableQuantity = expProduct?.IndexedProduct?.TrackInventory == true ? expProduct.AvailableQuantity : null;
        product.IsLowStock = product.AvailableQuantity <= lowStockThreshold;

        product.CurrentPrice = GetCurrentPrice(product);
        product.IsPriceChanged = product.CurrentPrice != null && IsPriceChanged(product.CurrentPrice, product.LastLine);

        if (product.ReorderIntervalDays is { } intervalDays)
        {
            var daysSinceLastOrder = Math.Max(0, (now.Date - product.LastOrderedDate.Date).Days);
            product.IsReorderDue = daysSinceLastOrder >= (int)Math.Round(intervalDays * ReorderDueRatio, MidpointRounding.AwayFromZero);
        }
    }

    protected virtual string GetBrandName(ExpProduct expProduct)
    {
        return expProduct?.IndexedProduct?.Properties
            ?.FirstOrDefault(x => x.Name.EqualsIgnoreCase(DefaultBrandPropertyName))
            ?.Values
            ?.FirstOrDefault(x => x.Value != null)
            ?.Value
            ?.ToString();
    }

    protected virtual ProductPrice GetCurrentPrice(ExpPurchasedProduct product)
    {
        return product.Product?.AllPrices?.FirstOrDefault();
    }

    protected virtual bool IsPriceChanged(ProductPrice currentPrice, PurchasedProductLine lastLine)
    {
        var paid = lastLine.PlacedPrice;

        // Prices in different currencies cannot be compared, and a free item has no price to change from.
        if (paid <= 0 || currentPrice.Currency?.Code.EqualsIgnoreCase(lastLine.Currency) != true)
        {
            return false;
        }

        return Math.Abs(GetComparablePrice(currentPrice, lastLine.Quantity).Amount - paid) / paid >= PriceChangeThreshold;
    }

    /// <summary>
    /// Below the first volume tier the tier price carries no catalog promotions, so the nominal price is used there.
    /// </summary>
    protected virtual Money GetComparablePrice(ProductPrice currentPrice, int quantity)
    {
        var tierPrice = currentPrice.GetTierPrice(quantity);

        return tierPrice.Quantity > (currentPrice.MinQuantity ?? 1) ? tierPrice.ActualPrice : currentPrice.ActualPrice;
    }

    protected virtual bool MatchesKeyword(ExpPurchasedProduct product, string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return true;
        }

        var words = keyword.Split((char[])null, StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase);
        var text = string.Join(' ', product.Name, product.Sku, product.BrandName);

        return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    protected virtual bool MatchesQuickFilter(ExpPurchasedProduct product, string quickFilter)
    {
        if (string.IsNullOrEmpty(quickFilter) || quickFilter.EqualsIgnoreCase(PurchasedProductQuickFilter.All))
        {
            return true;
        }

        if (quickFilter.EqualsIgnoreCase(PurchasedProductQuickFilter.ReorderDue))
        {
            return product.IsReorderDue;
        }

        if (quickFilter.EqualsIgnoreCase(PurchasedProductQuickFilter.PriceChanged))
        {
            return product.IsPriceChanged;
        }

        if (quickFilter.EqualsIgnoreCase(PurchasedProductQuickFilter.LowStock))
        {
            return product.IsLowStock;
        }

        return false;
    }

    protected virtual IList<PurchasedProductQuickFilter> GetQuickFilters(IList<ExpPurchasedProduct> products)
    {
        return PurchasedProductQuickFilter.Names
            .Select(name =>
            {
                var quickFilter = AbstractTypeFactory<PurchasedProductQuickFilter>.TryCreateInstance();
                quickFilter.Name = name;
                quickFilter.Count = products.Count(x => MatchesQuickFilter(x, name));
                return quickFilter;
            })
            .ToList();
    }

    protected virtual IEnumerable<ExpPurchasedProduct> Sort(IEnumerable<ExpPurchasedProduct> products, string sort)
    {
        var sortInfos = SortInfo.Parse(sort).DistinctBy(x => x.SortColumn, StringComparer.OrdinalIgnoreCase).ToList();
        if (sortInfos.Count == 0)
        {
            sortInfos.Add(new SortInfo { SortColumn = PurchasedProductSortFields.LastOrderedDate, SortDirection = SortDirection.Descending });
        }

        IOrderedEnumerable<ExpPurchasedProduct> result = null;

        foreach (var sortInfo in sortInfos)
        {
            result = SortBy(result, products, sortInfo);
        }

        // The same order on every page.
        return OrderBy(result, products, x => x.ProductId, descending: false, StringComparer.Ordinal);
    }

    /// <summary>
    /// Adds one sort column; an unknown column leaves the order as it is.
    /// </summary>
    protected virtual IOrderedEnumerable<ExpPurchasedProduct> SortBy(IOrderedEnumerable<ExpPurchasedProduct> ordered, IEnumerable<ExpPurchasedProduct> products, SortInfo sortInfo)
    {
        var descending = sortInfo.SortDirection == SortDirection.Descending;

        if (sortInfo.SortColumn.EqualsIgnoreCase(PurchasedProductSortFields.LastOrderedDate))
        {
            return OrderBy(ordered, products, x => x.LastOrderedDate, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(PurchasedProductSortFields.Quantity))
        {
            return OrderBy(ordered, products, x => x.Quantity, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(PurchasedProductSortFields.OrdersCount))
        {
            return OrderBy(ordered, products, x => x.OrdersCount, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(PurchasedProductSortFields.Name))
        {
            return OrderBy(ordered, products, x => x.Name ?? string.Empty, descending, StringComparer.OrdinalIgnoreCase);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(PurchasedProductSortFields.Price))
        {
            // Products without a current price go last in both directions.
            var withPriceFirst = OrderBy(ordered, products, x => x.CurrentPrice == null, descending: false);
            return OrderBy(withPriceFirst, products, x => x.CurrentPrice?.ActualPrice.Amount ?? 0m, descending);
        }

        return ordered;
    }

    protected static IOrderedEnumerable<ExpPurchasedProduct> OrderBy<TKey>(
        IOrderedEnumerable<ExpPurchasedProduct> ordered,
        IEnumerable<ExpPurchasedProduct> source,
        Func<ExpPurchasedProduct, TKey> keySelector,
        bool descending,
        IComparer<TKey> comparer = null)
    {
        if (ordered == null)
        {
            return descending ? source.OrderByDescending(keySelector, comparer) : source.OrderBy(keySelector, comparer);
        }

        return descending ? ordered.ThenByDescending(keySelector, comparer) : ordered.ThenBy(keySelector, comparer);
    }

    // The platform default may be shorter, e.g. when caching is disabled platform-wide.
    private static TimeSpan ShorterOf(TimeSpan? configured, TimeSpan expiration)
    {
        return configured.HasValue && configured.Value < expiration ? configured.Value : expiration;
    }
}
