namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// Who asks for the catalog data and in which store, currency and culture.
/// </summary>
public class PurchasedProductCatalogContext
{
    public string StoreId { get; set; }
    public string UserId { get; set; }
    public string OrganizationId { get; set; }

    /// <summary>
    /// Required: without it the price evaluator returns prices in every currency and the first one is taken.
    /// </summary>
    public string CurrencyCode { get; set; }

    public string CultureName { get; set; }
}
