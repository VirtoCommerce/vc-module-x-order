using System.Collections.Generic;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Queries;

public class SearchPurchasedProductsResponse
{
    public int TotalCount { get; set; }
    public IList<ExpPurchasedProduct> Results { get; set; } = [];

    /// <summary>
    /// How many products each quick filter would return for the same keyword.
    /// </summary>
    public IList<PurchasedProductQuickFilter> QuickFilters { get; set; } = [];
}
