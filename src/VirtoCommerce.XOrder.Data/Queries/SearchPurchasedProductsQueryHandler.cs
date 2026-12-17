using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using MediatR;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.Xapi.Core.Models.Facets;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Services;
using static VirtoCommerce.XCatalog.Core.ModuleConstants;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;
using XOrderSettings = VirtoCommerce.XOrder.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Data.Queries;

public class SearchPurchasedProductsQueryHandler :
    IQueryHandler<SearchCustomerPurchasedProductsQuery, SearchPurchasedProductsResponse>,
    IQueryHandler<SearchOrganizationPurchasedProductsQuery, SearchPurchasedProductsResponse>
{
    public const string SortByLastOrderedDate = "lastOrderedDate";
    public const string SortByQuantity = "quantity";
    public const string SortByOrdersCount = "ordersCount";
    public const string SortByName = "name";
    public const string SortByPrice = "price";

    private const int DefaultProductBatchSize = 100;
    private const double DefaultReorderDueRatio = 0.85;
    private const decimal DefaultPriceChangeThreshold = 0.005m;

    /// <summary>
    /// The order status facet's name, the same as the order search's status facet.
    /// </summary>
    public const string OrderStatusFacetName = "status";

    private static readonly string[] _productIncludeFields = ["price", "availabilityData", "properties"];

    private readonly IPurchasedProductLineService _purchasedProductLineService;
    private readonly IMediator _mediator;
    private readonly IStoreService _storeService;
    private readonly ILocalizableSettingService _localizableSettingService;

    public SearchPurchasedProductsQueryHandler(
        IPurchasedProductLineService purchasedProductLineService,
        IMediator mediator,
        IStoreService storeService,
        ILocalizableSettingService localizableSettingService)
    {
        _purchasedProductLineService = purchasedProductLineService;
        _mediator = mediator;
        _storeService = storeService;
        _localizableSettingService = localizableSettingService;
    }

    /// <summary>
    /// Catalog fields loaded for the current price, the stock and the brand.
    /// </summary>
    protected virtual IList<string> ProductIncludeFields => _productIncludeFields;

    protected virtual int ProductBatchSize => DefaultProductBatchSize;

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
        var criteria = AbstractTypeFactory<PurchasedProductCriteria>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        // The authorization handler sets CustomerId, except for an Administrator, who is not checked: their own orders then.
        criteria.CustomerId = request.CustomerId ?? request.UserId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchOrganizationPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductCriteria>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria, cancellationToken);
    }

    protected virtual async Task<SearchPurchasedProductsResponse> SearchAsync(SearchPurchasedProductsQuery request, PurchasedProductCriteria criteria, CancellationToken cancellationToken)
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

        await LoadCurrentProductsAsync(request, products, cancellationToken);

        var lowStockThreshold = await GetLowStockThresholdAsync(request.StoreId);
        var now = DateTime.UtcNow;

        foreach (var product in products)
        {
            EvaluateFlags(product, request, lowStockThreshold, now);
        }

        var found = products.Where(x => MatchesKeyword(x, request.Keyword)).ToList();
        // Each filter's counts leave out its own selection, so every option keeps showing what picking it would return.
        var foundInStatuses = found.Where(x => MatchesOrderStatuses(x, request.OrderStatuses)).ToList();
        var foundInQuickFilter = found.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var filtered = foundInStatuses.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var sorted = Sort(filtered, request.Sort).ToList();

        return new SearchPurchasedProductsResponse
        {
            TotalCount = sorted.Count,
            Results = sorted.Skip(request.Skip).Take(request.Take).ToList(),
            QuickFilters = GetQuickFilters(foundInStatuses),
            TermFacets = [await GetOrderStatusFacetAsync(foundInQuickFilter, request)],
        };
    }

    /// <summary>
    /// A product matches the statuses when any of its orders, a cancelled one included, has one of them.
    /// </summary>
    protected virtual bool MatchesOrderStatuses(ExpPurchasedProduct product, IList<string> orderStatuses)
    {
        if (orderStatuses.IsNullOrEmpty())
        {
            return true;
        }

        return product.Lines.Any(line => orderStatuses.Contains(line.Status, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The statuses the products were bought in, and the selected ones even when no product is left with them,
    /// in the order of the platform's order status dictionary (<c>Order.Status</c>), with their names in the request's language.
    /// </summary>
    protected virtual async Task<TermFacetResult> GetOrderStatusFacetAsync(IList<ExpPurchasedProduct> products, SearchPurchasedProductsQuery request)
    {
        var dictionary = (await _localizableSettingService.GetValuesAsync(OrderSettings.OrderStatus.Name, request.CultureName) ?? [])
            .Where(x => !string.IsNullOrEmpty(x.Key))
            .DistinctBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // A status is named by its dictionary key, whatever case the orders store it in.
        string ToTerm(string status) => dictionary.FirstOrDefault(x => x.Key.EqualsIgnoreCase(status))?.Key ?? status;

        var counts = products
            .SelectMany(product => product.Lines
                .Select(line => line.Status)
                .Where(status => !string.IsNullOrEmpty(status))
                .Select(ToTerm)
                .Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(term => term, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        var selected = (request.OrderStatuses ?? [])
            .Where(status => !string.IsNullOrEmpty(status))
            .Select(ToTerm)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A status no longer in the dictionary still has orders: it goes after the listed ones.
        var terms = counts.Keys
            .Union(selected, StringComparer.OrdinalIgnoreCase)
            .OrderBy(term => dictionary.FindIndex(x => x.Key.EqualsIgnoreCase(term)) is var index and >= 0 ? index : int.MaxValue)
            .ThenBy(term => term, StringComparer.OrdinalIgnoreCase);

        return new TermFacetResult
        {
            Name = OrderStatusFacetName,
            Terms = terms
                .Select(term => new FacetTerm
                {
                    Term = term,
                    Label = dictionary.FirstOrDefault(x => x.Key.EqualsIgnoreCase(term))?.Value is { Length: > 0 } label ? label : term,
                    Count = counts.GetValueOrDefault(term),
                    IsSelected = selected.Contains(term),
                })
                .ToList(),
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
                .ToList();

            var countedLines = allLines.Where(x => !x.IsCancelled).ToList();

            // Bought only in cancelled orders: not a purchased product.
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

    protected virtual async Task LoadCurrentProductsAsync(SearchPurchasedProductsQuery request, IList<ExpPurchasedProduct> products, CancellationToken cancellationToken)
    {
        if (products.Count == 0)
        {
            return;
        }

        var productsById = products.ToDictionary(x => x.ProductId, StringComparer.OrdinalIgnoreCase);

        foreach (var batch in productsById.Keys.Chunk(ProductBatchSize))
        {
            var query = AbstractTypeFactory<LoadProductsQuery>.TryCreateInstance();
            query.ObjectIds = batch;
            query.StoreId = request.StoreId;
            query.UserId = request.UserId;
            query.OrganizationId = request.OrganizationId;
            query.CurrencyCode = request.CurrencyCode;
            query.CultureName = request.CultureName;
            query.IncludeFields = ProductIncludeFields;

            var response = await _mediator.Send(query, cancellationToken);

            foreach (var expProduct in response.Products ?? [])
            {
                if (productsById.TryGetValue(expProduct.Id, out var product))
                {
                    product.Product = expProduct;
                }
            }
        }
    }

    protected virtual async Task<int> GetLowStockThresholdAsync(string storeId)
    {
        var store = await _storeService.GetByIdAsync(storeId);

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
    /// Catalog promotions apply to the nominal price only, so it is used until the quantity reaches a volume tier.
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

        var words = keyword.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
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
        string[] names =
        [
            PurchasedProductQuickFilter.All,
            PurchasedProductQuickFilter.ReorderDue,
            PurchasedProductQuickFilter.PriceChanged,
            PurchasedProductQuickFilter.LowStock,
        ];

        return names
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
        var sortInfos = SortInfo.Parse(sort).ToList();
        if (sortInfos.Count == 0)
        {
            sortInfos.Add(new SortInfo { SortColumn = SortByLastOrderedDate, SortDirection = SortDirection.Descending });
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

        if (sortInfo.SortColumn.EqualsIgnoreCase(SortByLastOrderedDate))
        {
            return OrderBy(ordered, products, x => x.LastOrderedDate, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(SortByQuantity))
        {
            return OrderBy(ordered, products, x => x.Quantity, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(SortByOrdersCount))
        {
            return OrderBy(ordered, products, x => x.OrdersCount, descending);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(SortByName))
        {
            return OrderBy(ordered, products, x => x.Name ?? string.Empty, descending, StringComparer.OrdinalIgnoreCase);
        }

        if (sortInfo.SortColumn.EqualsIgnoreCase(SortByPrice))
        {
            // Products without a current price go last in both directions.
            var withPriceFirst = OrderBy(ordered, products, x => x.CurrentPrice == null, descending: false);
            return OrderBy(withPriceFirst, products, x => x.CurrentPrice?.ActualPrice.Amount ?? 0m, descending);
        }

        return ordered;
    }

    private static IOrderedEnumerable<ExpPurchasedProduct> OrderBy<TKey>(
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
}
