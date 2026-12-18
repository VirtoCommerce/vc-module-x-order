using VirtoCommerce.Xapi.Core.Models;

namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// What the catalog says now about a purchased product that is still sold.
/// </summary>
public class PurchasedProductCatalogInfo
{
    public string ProductId { get; set; }
    public string BrandName { get; set; }

    /// <summary>
    /// Units available to order now; null when the product's inventory is not tracked.
    /// </summary>
    public long? AvailableQuantity { get; set; }

    /// <summary>
    /// The price the buyer would pay now; null when the product has no price.
    /// </summary>
    public ProductPrice Price { get; set; }
}
