using System;
using System.Collections.Generic;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Xapi.Core.Models;

namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// Counts, totals and "last" values come from orders and lines that were not cancelled.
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
    public PurchasedProductLine LastLine { get; set; }

    /// <summary>
    /// Summed over every line of the last order, not only the last line.
    /// </summary>
    public int LastQuantity { get; set; }

    /// <summary>
    /// Null until the product was ordered on at least two different days.
    /// </summary>
    public double? ReorderIntervalDays { get; set; }

    public bool IsReorderDue { get; set; }
    public bool IsPriceChanged { get; set; }
    public bool IsLowStock { get; set; }

    /// <summary>
    /// Null when the product is no longer sold (deleted or inactive) or has no price.
    /// </summary>
    public ProductPrice CurrentPrice { get; set; }

    /// <summary>
    /// Null when the product is no longer sold, has no price, is configurable, or is priced in another currency than the last order.
    /// </summary>
    public Money CurrentListPrice { get; set; }

    /// <summary>
    /// Null when the product is no longer sold (deleted or inactive) or its inventory is not tracked.
    /// </summary>
    public long? AvailableQuantity { get; set; }

    /// <summary>
    /// Cancelled lines included, newest first. Loaded only when the query asks for the orders.
    /// </summary>
    public IList<PurchasedProductLine> Lines { get; set; } = [];

    /// <summary>
    /// Statuses of all orders with the product, cancelled ones included.
    /// </summary>
    public IList<string> OrderStatuses { get; set; } = [];
}
