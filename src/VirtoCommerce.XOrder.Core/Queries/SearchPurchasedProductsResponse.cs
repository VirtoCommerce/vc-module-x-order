using System.Collections.Generic;
using VirtoCommerce.Xapi.Core.Models.Facets;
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

    /// <summary>
    /// The order status facet: how many products were bought in orders of each status, for the same keyword and quick filter.
    /// </summary>
    public IList<TermFacetResult> TermFacets { get; set; } = [];
}
