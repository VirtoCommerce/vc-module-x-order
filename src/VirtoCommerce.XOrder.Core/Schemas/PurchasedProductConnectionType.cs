using System.Collections.Generic;
using GraphQL.Types;
using GraphQL.Types.Relay;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Schemas;

public class PurchasedProductConnectionType<TNodeType> : ConnectionType<TNodeType>
    where TNodeType : IGraphType
{
    public PurchasedProductConnectionType()
    {
        Field<NonNullGraphType<ListGraphType<NonNullGraphType<PurchasedProductQuickFilterType>>>>("quickFilters")
            .Description("Quick filters with the number of products each returns")
            .Resolve(context => ((PurchasedProductConnection<ExpPurchasedProduct>)context.Source).QuickFilters);
    }
}

public class PurchasedProductConnection<TNode> : PagedConnection<TNode>
{
    public PurchasedProductConnection(IEnumerable<TNode> superset, int skip, int take, int totalCount)
        : base(superset, skip, take, totalCount)
    {
    }

    public IList<PurchasedProductQuickFilter> QuickFilters { get; set; } = [];
}
