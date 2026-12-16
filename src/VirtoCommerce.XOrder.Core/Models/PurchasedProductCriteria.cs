using VirtoCommerce.Platform.Core.Common;

namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// The orders whose line items make up a buyer's purchased products: one store, and the customer's own orders,
/// an organization's orders, or the customer's orders within an organization.
/// </summary>
public class PurchasedProductCriteria : ValueObject
{
    public string StoreId { get; set; }
    public string CustomerId { get; set; }
    public string OrganizationId { get; set; }
}
