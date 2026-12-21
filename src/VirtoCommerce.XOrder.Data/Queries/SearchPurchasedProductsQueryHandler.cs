using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.Xapi.Core.Models.Facets;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Services;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;
using XOrderSettings = VirtoCommerce.XOrder.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Data.Queries;

public class SearchPurchasedProductsQueryHandler :
    IQueryHandler<SearchCustomerPurchasedProductsQuery, SearchPurchasedProductsResponse>,
    IQueryHandler<SearchOrganizationPurchasedProductsQuery, SearchPurchasedProductsResponse>
{
    private const double DefaultReorderDueRatio = 0.85;
    private const decimal DefaultPriceChangeThreshold = 0m;

    /// <summary>
    /// The order status facet's name, the same as the order search's status facet.
    /// </summary>
    public const string OrderStatusFacetName = "status";

    private static readonly string[] _ordersFieldPaths = ["items.orders", "edges.node.orders"];

    private readonly IPurchasedProductHistoryService _purchasedProductHistoryService;
    private readonly IPurchasedProductCatalogService _purchasedProductCatalogService;
    private readonly IStoreService _storeService;
    private readonly TimeProvider _timeProvider;
    private readonly ILocalizableSettingService _localizableSettingService;

    public SearchPurchasedProductsQueryHandler(
        IPurchasedProductHistoryService purchasedProductHistoryService,
        IPurchasedProductCatalogService purchasedProductCatalogService,
        IStoreService storeService,
        TimeProvider timeProvider,
        ILocalizableSettingService localizableSettingService)
    {
        _purchasedProductHistoryService = purchasedProductHistoryService;
        _purchasedProductCatalogService = purchasedProductCatalogService;
        _storeService = storeService;
        _timeProvider = timeProvider;
        _localizableSettingService = localizableSettingService;
    }

    /// <summary>
    /// Share of the usual interval between orders after which a product counts as due for reorder.
    /// </summary>
    protected virtual double ReorderDueRatio => DefaultReorderDueRatio;

    /// <summary>
    /// Relative difference between the two catalog prices above which the price counts as changed.
    /// </summary>
    protected virtual decimal PriceChangeThreshold => DefaultPriceChangeThreshold;

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchCustomerPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductHistoryRequest>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        // Authorization sets the customer for everyone but an administrator, who then gets their own orders.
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
        var orderStatuses = await LoadOrderStatusesAsync(criteria, found);

        // Each filter's counts leave out its own selection, so every option keeps showing what picking it would return.
        var foundInStatuses = found.Where(x => MatchesOrderStatuses(orderStatuses[x.ProductId], request.OrderStatuses)).ToList();
        var foundInQuickFilter = found.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var filtered = foundInStatuses.Where(x => MatchesQuickFilter(x, request.QuickFilter)).ToList();
        var page = Sort(filtered, request.Sort).Skip(request.Skip).Take(request.Take).ToList();

        if (IsOrdersRequested(request))
        {
            await LoadOrdersAsync(criteria, page);
        }

        return new SearchPurchasedProductsResponse
        {
            TotalCount = filtered.Count,
            Results = page,
            QuickFilters = GetQuickFilters(foundInStatuses),
            TermFacets = [await GetOrderStatusFacetAsync(foundInQuickFilter, orderStatuses, request)],
        };
    }

    /// <summary>
    /// The statuses of the orders each product was bought in, cancelled ones included.
    /// </summary>
    protected virtual async Task<ILookup<string, string>> LoadOrderStatusesAsync(PurchasedProductHistoryRequest criteria, IList<ExpPurchasedProduct> products)
    {
        if (products.Count == 0)
        {
            return Array.Empty<string>().ToLookup(x => x, StringComparer.OrdinalIgnoreCase);
        }

        var lines = await _purchasedProductHistoryService.GetLinesAsync(criteria, products.Select(x => x.ProductId).ToList());

        return lines
            .Where(x => !string.IsNullOrEmpty(x.OrderStatus))
            .ToLookup(x => x.ProductId, x => x.OrderStatus, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A product matches the statuses when any of its orders, a cancelled one included, has one of them.
    /// </summary>
    protected virtual bool MatchesOrderStatuses(IEnumerable<string> productOrderStatuses, IList<string> orderStatuses)
    {
        if (orderStatuses.IsNullOrEmpty())
        {
            return true;
        }

        return productOrderStatuses.Any(status => orderStatuses.Contains(status, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The statuses the products were bought in, and the selected ones even when no product is left with them,
    /// in the order of the platform's order status dictionary (<c>Order.Status</c>), with their names in the request's language.
    /// </summary>
    protected virtual async Task<TermFacetResult> GetOrderStatusFacetAsync(IList<ExpPurchasedProduct> products, ILookup<string, string> orderStatuses, SearchPurchasedProductsQuery request)
    {
        var dictionary = (await _localizableSettingService.GetValuesAsync(OrderSettings.OrderStatus.Name, request.CultureName) ?? [])
            .Where(x => !string.IsNullOrEmpty(x.Key))
            .DistinctBy(x => x.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // A status is named by its dictionary key, whatever case the orders store it in.
        string ToTerm(string status) => dictionary.FirstOrDefault(x => x.Key.EqualsIgnoreCase(status))?.Key ?? status;

        var counts = products
            .SelectMany(product => orderStatuses[product.ProductId]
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
    /// Gaps between distinct order days, so several orders on one day do not shorten the interval.
    /// </summary>
    protected virtual double? GetReorderIntervalDays(PurchasedProductSummary summary)
    {
        var gapsCount = summary.OrderDaysCount - 1;

        if (gapsCount < 1)
        {
            return null;
        }

        return (summary.LastLine.OrderDate.Date - summary.FirstOrderDate.Date).TotalDays / gapsCount;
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
        var context = AbstractTypeFactory<PurchasedProductCatalogContext>.TryCreateInstance();
        context.StoreId = request.StoreId;
        context.UserId = request.UserId;
        context.OrganizationId = request.OrganizationId;
        // Without a currency the price evaluator returns prices in every currency.
        context.CurrencyCode = request.CurrencyCode ?? store?.DefaultCurrency;
        context.CultureName = request.CultureName;

        var catalogInfos = await _purchasedProductCatalogService.GetCatalogInfosAsync(context, products.Select(x => x.ProductId).ToList(), cancellationToken);

        return catalogInfos.ToDictionary(x => x.ProductId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A product missing from the catalog data is no longer sold (deleted or inactive).
    /// </summary>
    protected virtual void ApplyCatalogInfo(ExpPurchasedProduct product, PurchasedProductCatalogInfo catalogInfo)
    {
        product.BrandName = catalogInfo?.BrandName;
        product.AvailableQuantity = catalogInfo?.AvailableQuantity;
        product.CurrentPrice = catalogInfo?.Price;
        product.CurrentListPrice = catalogInfo is { IsConfigurable: false, Price: not null } ? GetCurrentListPrice(catalogInfo, product.LastLine) : null;
    }

    /// <summary>
    /// The list price the cart puts into a line of the last ordered quantity, so it compares with the order line's price before discounts.
    /// </summary>
    protected virtual Money GetCurrentListPrice(PurchasedProductCatalogInfo catalogInfo, PurchasedProductLine lastLine)
    {
        var currency = catalogInfo.Price.Currency;

        // Prices in different currencies cannot be compared.
        if (currency?.Code.EqualsIgnoreCase(lastLine.Currency) != true)
        {
            return null;
        }

        var price = catalogInfo.Prices.LastOrDefault(x => x.MinQuantity <= lastLine.Quantity) ?? catalogInfo.Prices.FirstOrDefault();

        return price == null ? null : new Money(price.List, currency);
    }

    protected virtual int GetLowStockThreshold(Store store)
    {
        return store?.Settings.GetValue<int>(XOrderSettings.PurchasedProductsLowStockThreshold)
            ?? XOrderSettings.DefaultPurchasedProductsLowStockThreshold;
    }

    protected virtual void EvaluateFlags(ExpPurchasedProduct product, SearchPurchasedProductsQuery request, int lowStockThreshold, DateTime now)
    {
        product.IsLowStock = product.AvailableQuantity <= lowStockThreshold;
        product.IsPriceChanged = product.CurrentListPrice != null && IsPriceChanged(product.CurrentListPrice, product.LastLine);

        if (product.ReorderIntervalDays is { } intervalDays)
        {
            var daysSinceLastOrder = Math.Max(0, (now.Date - product.LastOrderedDate.Date).Days);
            product.IsReorderDue = daysSinceLastOrder >= Math.Ceiling(intervalDays * ReorderDueRatio);
        }
    }

    protected virtual bool IsPriceChanged(Money currentListPrice, PurchasedProductLine lastLine)
    {
        var lastPrice = lastLine.Price;

        // A free item has no price to change from.
        if (lastPrice <= 0)
        {
            return false;
        }

        return Math.Abs(currentListPrice.InternalAmount - lastPrice) / lastPrice > PriceChangeThreshold;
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

        IOrderedEnumerable<ExpPurchasedProduct> result = null;

        foreach (var sortInfo in sortInfos)
        {
            result = SortBy(result, products, sortInfo);
        }

        result ??= SortBy(null, products, new SortInfo { SortColumn = PurchasedProductSortFields.LastOrderedDate, SortDirection = SortDirection.Descending });

        // The same order on every page.
        return OrderBy(result, products, x => x.ProductId, descending: false, StringComparer.Ordinal);
    }

    /// <summary>
    /// Returns the order unchanged for an unknown column, so the default sort can apply.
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
}
