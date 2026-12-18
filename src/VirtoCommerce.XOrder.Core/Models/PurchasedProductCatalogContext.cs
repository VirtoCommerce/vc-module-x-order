namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// Who asks for the catalog data and in which store, currency and culture.
/// </summary>
public class PurchasedProductCatalogContext
{
    public string StoreId { get; set; }
    public string UserId { get; set; }
    public string OrganizationId { get; set; }
    public string CurrencyCode { get; set; }
    public string CultureName { get; set; }
}
