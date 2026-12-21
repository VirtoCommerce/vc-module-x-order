using System.Collections.Generic;
using System.Linq;
using GraphQL.Types;
using GraphQL.Types.Relay;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Models.Facets;
using VirtoCommerce.XOrder.Core.Models;
using CoreFacets = VirtoCommerce.Xapi.Core.Schemas.Facets;

namespace VirtoCommerce.XOrder.Core.Schemas;

public class PurchasedProductConnectionType<TNodeType> : ConnectionType<TNodeType>
    where TNodeType : IGraphType
{
    public PurchasedProductConnectionType()
    {
        Field<NonNullGraphType<ListGraphType<NonNullGraphType<PurchasedProductQuickFilterType>>>>("quickFilters")
            .Description("Quick filters with the number of products each returns")
            .Resolve(context => ((PurchasedProductConnection<ExpPurchasedProduct>)context.Source).QuickFilters);

        Field<NonNullGraphType<ListGraphType<NonNullGraphType<CoreFacets.TermFacetResultType>>>>("term_facets")
            .Description("Term facets: the order status facet")
            .Resolve(context => ((PurchasedProductConnection<ExpPurchasedProduct>)context.Source).Facets.OfType<TermFacetResult>());
    }
}

public class PurchasedProductConnection<TNode> : PagedConnection<TNode>
{
    public PurchasedProductConnection(IEnumerable<TNode> superset, int skip, int take, int totalCount)
        : base(superset, skip, take, totalCount)
    {
    }

    public IList<PurchasedProductQuickFilter> QuickFilters { get; set; } = [];

    public IList<FacetResult> Facets { get; set; } = [];
}
