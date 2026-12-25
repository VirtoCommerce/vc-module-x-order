using System.Collections.Generic;
using VirtoCommerce.Xapi.Core.Models;
using Price = VirtoCommerce.PricingModule.Core.Model.Price;

namespace VirtoCommerce.XOrder.Core.Models;

/// <summary>
/// Only for a product that is still sold.
/// </summary>
public class PurchasedProductCatalogInfo
{
    public string ProductId { get; set; }
    public string BrandName { get; set; }

    /// <summary>
    /// Null when the product's inventory is not tracked.
    /// </summary>
    public long? AvailableQuantity { get; set; }

    public ProductPrice Price { get; set; }

    /// <summary>
    /// The price list rows in the context currency, by minimum quantity. Unlike <see cref="Price"/>, each tier keeps its own list price.
    /// </summary>
    public IList<Price> Prices { get; set; } = [];

    public bool IsConfigurable { get; set; }
}
