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
    private const int DefaultCatalogCacheExpirationMinutes = 1;
    private const double DefaultReorderDueRatio = 0.85;
    private const decimal DefaultPriceChangeThreshold = 0.005m;

    private static readonly string[] _requiredProductIncludeFields = ["price", "availabilityData.isActive"];
    private static readonly string[] _ordersFieldPaths = ["items.orders", "edges.node.orders"];

    private readonly IPurchasedProductHistoryService _purchasedProductHistoryService;
    private readonly IMediator _mediator;
    private readonly IStoreService _storeService;
    private readonly TimeProvider _timeProvider;
    private readonly IPlatformMemoryCache _platformMemoryCache;

    public SearchPurchasedProductsQueryHandler(
        IPurchasedProductHistoryService purchasedProductHistoryService,
        IMediator mediator,
        IStoreService storeService,
        TimeProvider timeProvider,
        IPlatformMemoryCache platformMemoryCache)
    {
        _purchasedProductHistoryService = purchasedProductHistoryService;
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
    /// How long the catalog data of a buyer's purchases is reused. Only price, price list assignment and promotion changes expire it sooner, so this bounds how old the stock and the brand can be.
    /// </summary>
    protected virtual TimeSpan CatalogCacheExpiration => TimeSpan.FromMinutes(DefaultCatalogCacheExpirationMinutes);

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
        var criteria = AbstractTypeFactory<PurchasedProductHistoryRequest>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        // The authorization handler sets CustomerId, except for an Administrator, who is not checked: their own orders then.
        criteria.CustomerId = request.CustomerId ?? request.UserId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchOrganizationPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductHistoryRequest>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    protected virtual async Task<SearchPurchasedProductsResponse> SearchAsync(SearchPurchasedProductsQuery request, PurchasedProductHistoryRequest criteria, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(criteria.StoreId))
        {
            throw new ExecutionError("Store Id is required.") { Code = Constants.ValidationErrorCode };
        }

        if (string.IsNullOrEmpty(criteria.CustomerId) && string.IsNullOrEmpty(criteria.OrganizationId))
        {
            throw new ExecutionError("Organization Id is required.") { Code = Constants.ValidationErrorCode };
        }

        var summaries = await _purchasedProductHistoryService.GetSummariesAsync(criteria);

        if (!request.ProductIds.IsNullOrEmpty())
        {
            var productIds = request.ProductIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            summaries = summaries.Where(x => productIds.Contains(x.ProductId)).ToList();
        }

        var products = summaries.Select(CreatePurchasedProduct).ToList();
        var store = await _storeService.GetByIdAsync(request.StoreId);
        var catalogInfos = await LoadCatalogInfosAsync(request, store, products, cancellationToken);

        var lowStockThreshold = GetLowStockThreshold(store);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        foreach (var product in products)
        {
            ApplyCatalogInfo(product, catalogInfos.GetValueOrDefault(product.ProductId));
            EvaluateFlags(product, request, lowStockThreshold, now);
        }

        var found = products.Where(x => MatchesKeyword(x, request.Keyword)).ToList();
        var filtered = found.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var page = Sort(filtered, request.Sort).Skip(request.Skip).Take(request.Take).ToList();

        if (IsOrdersRequested(request))
        {
            await LoadOrdersAsync(criteria, page);
        }

        return new SearchPurchasedProductsResponse
        {
            TotalCount = filtered.Count,
            Results = page,
            QuickFilters = GetQuickFilters(found),
        };
    }

    protected virtual ExpPurchasedProduct CreatePurchasedProduct(PurchasedProductSummary summary)
    {
        var lastLine = summary.LastLine;

        var product = AbstractTypeFactory<ExpPurchasedProduct>.TryCreateInstance();
        product.ProductId = summary.ProductId;
        product.Name = lastLine.Name;
        product.Sku = lastLine.Sku;
        product.ImageUrl = lastLine.ImageUrl;
        product.CatalogId = lastLine.CatalogId;
        product.CategoryId = lastLine.CategoryId;
        product.OrdersCount = summary.OrdersCount;
        product.Quantity = summary.Quantity;
        product.LastOrderedDate = lastLine.OrderDate;
        product.LastLine = lastLine;
        product.LastQuantity = summary.LastQuantity;
        product.ReorderIntervalDays = GetReorderIntervalDays(summary);

        return product;
    }

    /// <summary>
    /// The average gap between consecutive order days: the days from the first to the last one, divided by the number of gaps.
    /// </summary>
    protected virtual int? GetReorderIntervalDays(PurchasedProductSummary summary)
    {
        var gapsCount = summary.OrderDaysCount - 1;

        if (gapsCount < 1)
        {
            return null;
        }

        var averageDays = (summary.LastLine.OrderDate.Date - summary.FirstOrderDate.Date).TotalDays / gapsCount;

        return Math.Max(1, (int)Math.Round(averageDays, MidpointRounding.AwayFromZero));
    }

    protected virtual bool IsOrdersRequested(SearchPurchasedProductsQuery request)
    {
        return request.IncludeFields.Any(field => _ordersFieldPaths.Any(path =>
            field.EqualsIgnoreCase(path) || field.StartsWith($"{path}.", StringComparison.OrdinalIgnoreCase)));
    }

    protected virtual async Task LoadOrdersAsync(PurchasedProductHistoryRequest criteria, IList<ExpPurchasedProduct> products)
    {
        if (products.Count == 0)
        {
            return;
        }

        var lines = await _purchasedProductHistoryService.GetLinesAsync(criteria, products.Select(x => x.ProductId).ToList());
        var linesByProductId = lines.ToLookup(x => x.ProductId, StringComparer.OrdinalIgnoreCase);

        foreach (var product in products)
        {
            product.Lines = linesByProductId[product.ProductId]
                .OrderByDescending(x => x.OrderDate)
                .ThenByDescending(x => x.OrderNumber)
                .ThenByDescending(x => x.Quantity)
                .ToList();
        }
    }

    protected virtual async Task<IReadOnlyDictionary<string, PurchasedProductCatalogInfo>> LoadCatalogInfosAsync(SearchPurchasedProductsQuery request, Store store, IList<ExpPurchasedProduct> products, CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return new Dictionary<string, PurchasedProductCatalogInfo>();
        }

        var productIds = products
            .Select(x => x.ProductId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var catalogInfos = await GetCatalogInfosAsync(request, store, productIds, cancellationToken);

        return catalogInfos.ToDictionary(x => x.ProductId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The catalog data is cached and shared with later requests, so it must not be changed.
    /// </summary>
    protected virtual async Task<IList<PurchasedProductCatalogInfo>> GetCatalogInfosAsync(SearchPurchasedProductsQuery request, Store store, IList<string> productIds, CancellationToken cancellationToken)
    {
        var cacheKey = GetCatalogInfosCacheKey(request, store, productIds);

        return await _platformMemoryCache.GetOrCreateExclusiveAsync(cacheKey, async options =>
        {
            ConfigureCatalogInfosCache(options);

            return await LoadCatalogInfosNoCacheAsync(request, store, productIds, cancellationToken);
        });
    }

    /// <summary>
    /// Hashes the catalog query that loads all the products, so the key covers every input of the load.
    /// </summary>
    protected virtual string GetCatalogInfosCacheKey(SearchPurchasedProductsQuery request, Store store, IList<string> productIds)
    {
        return CacheKey.With(GetType(), nameof(GetCatalogInfosAsync), CreateLoadProductsQuery(request, store, productIds).GetJsonSha256Hex());
    }

    protected virtual void ConfigureCatalogInfosCache(MemoryCacheEntryOptions options)
    {
        options.AddExpirationToken(GenericCachingRegion<Price>.CreateChangeToken());
        options.AddExpirationToken(GenericCachingRegion<PricelistAssignment>.CreateChangeToken());
        options.AddExpirationToken(GenericSearchCachingRegion<Promotion>.CreateChangeToken());
        options.AbsoluteExpirationRelativeToNow = ShorterOf(options.AbsoluteExpirationRelativeToNow, CatalogCacheExpiration);
        options.SlidingExpiration = null;
    }

    protected virtual async Task<IList<PurchasedProductCatalogInfo>> LoadCatalogInfosNoCacheAsync(SearchPurchasedProductsQuery request, Store store, IList<string> productIds, CancellationToken cancellationToken)
    {
        var result = new List<PurchasedProductCatalogInfo>();

        foreach (var batch in productIds.Chunk(ProductBatchSize))
        {
            var response = await _mediator.Send(CreateLoadProductsQuery(request, store, batch), cancellationToken);

            // Loading by id, unlike a catalog search, also returns inactive products, which are no longer sold.
            result.AddRange((response.Products ?? []).Where(x => x.IndexedProduct?.IsActive == true).Select(CreateCatalogInfo));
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

    protected virtual PurchasedProductCatalogInfo CreateCatalogInfo(ExpProduct expProduct)
    {
        var catalogInfo = AbstractTypeFactory<PurchasedProductCatalogInfo>.TryCreateInstance();
        catalogInfo.ProductId = expProduct.Id;
        catalogInfo.BrandName = GetBrandName(expProduct);
        catalogInfo.AvailableQuantity = expProduct.IndexedProduct?.TrackInventory == true ? expProduct.AvailableQuantity : null;
        catalogInfo.Price = GetCurrentPrice(expProduct);

        return catalogInfo;
    }

    protected virtual string GetBrandName(ExpProduct expProduct)
    {
        return expProduct.IndexedProduct?.Properties
            ?.FirstOrDefault(x => x.Name.EqualsIgnoreCase(DefaultBrandPropertyName))
            ?.Values
            ?.FirstOrDefault(x => x.Value != null)
            ?.Value
            ?.ToString();
    }

    protected virtual ProductPrice GetCurrentPrice(ExpProduct expProduct)
    {
        return expProduct.AllPrices?.FirstOrDefault();
    }

    /// <summary>
    /// A product missing from the catalog data is no longer sold (deleted or inactive).
    /// </summary>
    protected virtual void ApplyCatalogInfo(ExpPurchasedProduct product, PurchasedProductCatalogInfo catalogInfo)
    {
        product.BrandName = catalogInfo?.BrandName;
        product.AvailableQuantity = catalogInfo?.AvailableQuantity;
        product.CurrentPrice = catalogInfo?.Price;
    }

    protected virtual int GetLowStockThreshold(Store store)
    {
        return store?.Settings.GetValue<int>(XOrderSettings.PurchasedProductsLowStockThreshold)
            ?? Convert.ToInt32(XOrderSettings.PurchasedProductsLowStockThreshold.DefaultValue);
    }

    protected virtual void EvaluateFlags(ExpPurchasedProduct product, SearchPurchasedProductsQuery request, int lowStockThreshold, DateTime now)
    {
        product.IsLowStock = product.AvailableQuantity <= lowStockThreshold;
        product.IsPriceChanged = product.CurrentPrice != null && IsPriceChanged(product.CurrentPrice, product.LastLine);

        if (product.ReorderIntervalDays is { } intervalDays)
        {
            var daysSinceLastOrder = Math.Max(0, (now.Date - product.LastOrderedDate.Date).Days);
            product.IsReorderDue = daysSinceLastOrder >= (int)Math.Round(intervalDays * ReorderDueRatio, MidpointRounding.AwayFromZero);
        }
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
