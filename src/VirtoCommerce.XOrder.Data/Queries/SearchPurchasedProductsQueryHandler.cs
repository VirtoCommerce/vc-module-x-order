using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Services;
using static VirtoCommerce.XCatalog.Core.ModuleConstants;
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

    private static readonly string[] _productIncludeFields = ["price", "availabilityData", "properties"];

    private readonly IPurchasedProductLineService _purchasedProductLineService;
    private readonly IMediator _mediator;
    private readonly IStoreService _storeService;

    public SearchPurchasedProductsQueryHandler(
        IPurchasedProductLineService purchasedProductLineService,
        IMediator mediator,
        IStoreService storeService)
    {
        _purchasedProductLineService = purchasedProductLineService;
        _mediator = mediator;
        _storeService = storeService;
    }

    /// <summary>
    /// Catalog fields loaded for the current price, the stock and the brand.
    /// </summary>
    protected virtual IList<string> ProductIncludeFields => _productIncludeFields;

    /// <summary>
    /// How many products one catalog request loads.
    /// </summary>
    protected virtual int ProductBatchSize => 100;

    /// <summary>
    /// Share of the usual interval between orders after which a product counts as due for reorder.
    /// </summary>
    protected virtual double ReorderDueRatio => 0.85;

    /// <summary>
    /// Relative difference between the current price and the last price paid from which the price counts as changed.
    /// </summary>
    protected virtual decimal PriceChangeThreshold => 0.005m;

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchCustomerPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductCriteria>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        // The authorization handler sets CustomerId, except for an Administrator, who is not checked: their own orders then.
        criteria.CustomerId = request.CustomerId ?? request.UserId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria);
    }

    public virtual Task<SearchPurchasedProductsResponse> Handle(SearchOrganizationPurchasedProductsQuery request, CancellationToken cancellationToken)
    {
        var criteria = AbstractTypeFactory<PurchasedProductCriteria>.TryCreateInstance();
        criteria.StoreId = request.StoreId;
        criteria.OrganizationId = request.OrganizationId;

        return SearchAsync(request, criteria);
    }

    protected virtual async Task<SearchPurchasedProductsResponse> SearchAsync(SearchPurchasedProductsQuery request, PurchasedProductCriteria criteria)
    {
        var lines = await _purchasedProductLineService.GetLinesAsync(criteria);

        if (!request.ProductIds.IsNullOrEmpty())
        {
            var productIds = request.ProductIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lines = lines.Where(x => productIds.Contains(x.ProductId)).ToList();
        }

        var products = GroupByProduct(lines);

        await LoadCurrentProductsAsync(request, products);

        var lowStockThreshold = await GetLowStockThresholdAsync(request.StoreId);
        var now = DateTime.UtcNow;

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

    protected virtual IList<PurchasedProduct> GroupByProduct(IEnumerable<PurchasedProductLine> lines)
    {
        var result = new List<PurchasedProduct>();

        foreach (var group in lines.Where(x => !string.IsNullOrEmpty(x.ProductId)).GroupBy(x => x.ProductId))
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

            var product = AbstractTypeFactory<PurchasedProduct>.TryCreateInstance();
            product.ProductId = group.Key;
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

    /// <summary>
    /// Average days between the orders of the product, or null when there is no interval yet.
    /// </summary>
    protected virtual int? GetReorderIntervalDays(IList<PurchasedProductLine> countedLines)
    {
        var orderDates = countedLines
            .GroupBy(x => x.OrderId)
            .Select(x => x.First().OrderDate)
            .OrderByDescending(x => x)
            .ToList();

        var gaps = orderDates
            .Zip(orderDates.Skip(1), (newer, older) => newer - older)
            .Where(x => x > TimeSpan.Zero)
            .ToList();

        if (gaps.Count == 0)
        {
            return null;
        }

        var averageDays = gaps.Average(x => x.TotalDays);

        return Math.Max(1, (int)Math.Round(averageDays, MidpointRounding.AwayFromZero));
    }

    protected virtual async Task LoadCurrentProductsAsync(SearchPurchasedProductsQuery request, IList<PurchasedProduct> products)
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

            var response = await _mediator.Send(query);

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

    protected virtual void EvaluateFlags(PurchasedProduct product, SearchPurchasedProductsQuery request, int lowStockThreshold, DateTime now)
    {
        var expProduct = product.Product;

        product.BrandName = GetBrandName(expProduct);
        product.AvailableQuantity = expProduct?.IndexedProduct?.TrackInventory == true ? expProduct.AvailableQuantity : null;
        product.IsLowStock = product.AvailableQuantity <= lowStockThreshold;

        var currentPrice = GetCurrentPrice(product);
        product.IsPriceChanged = currentPrice != null && IsPriceChanged(currentPrice, product.LastLine);

        if (product.ReorderIntervalDays is { } intervalDays)
        {
            var daysSinceLastOrder = Math.Max(0, (int)Math.Round((now - product.LastOrderedDate).TotalDays, MidpointRounding.AwayFromZero));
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

    protected virtual ProductPrice GetCurrentPrice(PurchasedProduct product)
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

        return Math.Abs(currentPrice.ActualPrice.Amount - paid) / paid >= PriceChangeThreshold;
    }

    protected virtual bool MatchesKeyword(PurchasedProduct product, string keyword)
    {
        if (string.IsNullOrWhiteSpace(keyword))
        {
            return true;
        }

        var words = keyword.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var text = string.Join(' ', product.Name, product.Sku, product.BrandName);

        return words.All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    protected virtual bool MatchesQuickFilter(PurchasedProduct product, string quickFilter)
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

    protected virtual IList<PurchasedProductQuickFilter> GetQuickFilters(IList<PurchasedProduct> products)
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

    protected virtual IEnumerable<PurchasedProduct> Sort(IEnumerable<PurchasedProduct> products, string sort)
    {
        var sortInfos = SortInfo.Parse(sort).ToList();
        if (sortInfos.Count == 0)
        {
            sortInfos.Add(new SortInfo { SortColumn = SortByLastOrderedDate, SortDirection = SortDirection.Descending });
        }

        IOrderedEnumerable<PurchasedProduct> result = null;

        foreach (var sortInfo in sortInfos)
        {
            var descending = sortInfo.SortDirection == SortDirection.Descending;

            if (sortInfo.SortColumn.EqualsIgnoreCase(SortByLastOrderedDate))
            {
                result = OrderBy(result, products, x => x.LastOrderedDate, descending);
            }
            else if (sortInfo.SortColumn.EqualsIgnoreCase(SortByQuantity))
            {
                result = OrderBy(result, products, x => x.Quantity, descending);
            }
            else if (sortInfo.SortColumn.EqualsIgnoreCase(SortByOrdersCount))
            {
                result = OrderBy(result, products, x => x.OrdersCount, descending);
            }
            else if (sortInfo.SortColumn.EqualsIgnoreCase(SortByName))
            {
                result = OrderBy(result, products, x => x.Name ?? string.Empty, descending, StringComparer.OrdinalIgnoreCase);
            }
            else if (sortInfo.SortColumn.EqualsIgnoreCase(SortByPrice))
            {
                // Products without a current price go last in both directions.
                result = OrderBy(result, products, x => GetCurrentPrice(x) == null, descending: false);
                result = OrderBy(result, products, x => GetCurrentPrice(x)?.ActualPrice.Amount ?? 0m, descending);
            }
        }

        // The same order on every page.
        return OrderBy(result, products, x => x.ProductId, descending: false, StringComparer.Ordinal);
    }

    private static IOrderedEnumerable<PurchasedProduct> OrderBy<TKey>(
        IOrderedEnumerable<PurchasedProduct> ordered,
        IEnumerable<PurchasedProduct> source,
        Func<PurchasedProduct, TKey> keySelector,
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
