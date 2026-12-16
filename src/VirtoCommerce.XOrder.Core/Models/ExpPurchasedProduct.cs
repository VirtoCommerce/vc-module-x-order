using System;
using System.Collections.Generic;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.XCatalog.Core.Models;

namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// A product the buyer has bought, aggregated across the orders in their scope.
/// Counts, totals and "last" values come from orders that were not cancelled.
/// </summary>
public class ExpPurchasedProduct
{
    public string ProductId { get; set; }
    public string Name { get; set; }
    public string Sku { get; set; }
    public string ImageUrl { get; set; }
    public string CatalogId { get; set; }
    public string CategoryId { get; set; }
    public string BrandName { get; set; }

    public int OrdersCount { get; set; }
    public int Quantity { get; set; }

    public DateTime LastOrderedDate { get; set; }
    /// <summary>
    /// A line of the last order with the product: its price is the last price paid.
    /// </summary>
    public PurchasedProductLine LastLine { get; set; }

    /// <summary>
    /// Units in the last order with the product.
    /// </summary>
    public int LastQuantity { get; set; }

    /// <summary>
    /// Average number of days between the orders of this product; null until it was ordered at least twice on different days.
    /// </summary>
    public int? ReorderIntervalDays { get; set; }

    public bool IsReorderDue { get; set; }
    public bool IsPriceChanged { get; set; }
    public bool IsLowStock { get; set; }

    /// <summary>
    /// The product as the catalog serves it now (current price and stock); null when it is no longer in the catalog.
    /// </summary>
    public ExpProduct Product { get; set; }

    /// <summary>
    /// The price the buyer would pay now; null when the catalog has no price for it.
    /// </summary>
    public ProductPrice CurrentPrice { get; set; }

    /// <summary>
    /// Units available to order now; null when the product is not in the catalog or its inventory is not tracked.
    /// </summary>
    public long? AvailableQuantity { get; set; }

    /// <summary>
    /// Every order line with this product, cancelled ones included, newest first.
    /// </summary>
    public IList<PurchasedProductLine> Lines { get; set; } = [];
}
