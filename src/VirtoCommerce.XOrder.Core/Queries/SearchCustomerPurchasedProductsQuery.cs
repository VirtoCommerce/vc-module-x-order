namespace VirtoCommerce.XOrder.Core.Queries;

/// <summary>
/// The same scope as the customer's order list: their own orders, within their current organization when they have one.
/// </summary>
public class SearchCustomerPurchasedProductsQuery : SearchPurchasedProductsQuery
{
    /// <summary>
    /// The signed-in user; never taken from the request.
    /// </summary>
    public string CustomerId { get; set; }
}
