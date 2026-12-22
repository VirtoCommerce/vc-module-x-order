using VirtoCommerce.Xapi.Core.Schemas;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Schemas;

public class PurchasedProductQuickFilterType : ExtendableGraphType<PurchasedProductQuickFilter>
{
    public PurchasedProductQuickFilterType()
    {
        Name = "PurchasedProductQuickFilter";

        Field(x => x.Name, nullable: false).Description("Quick filter: all, reorderDue, priceChanged or lowStock");
        Field(x => x.Count, nullable: false).Description("Number of products the filter returns for the same keyword");
    }
}
