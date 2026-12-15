namespace VirtoCommerce.XOrder.Core.Models;

public class PurchasedProductQuickFilter
{
    public const string All = "all";
    public const string ReorderDue = "reorderDue";
    public const string PriceChanged = "priceChanged";
    public const string LowStock = "lowStock";

    public string Name { get; set; }
    public int Count { get; set; }
}
