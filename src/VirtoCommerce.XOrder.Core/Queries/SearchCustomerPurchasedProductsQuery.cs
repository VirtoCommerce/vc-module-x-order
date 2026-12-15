namespace VirtoCommerce.XOrder.Core.Queries;

/// <summary>
/// Products from the signed-in customer's own orders, within their current organization when they have one: the scope of the "orders" query.
/// </summary>
public class SearchCustomerPurchasedProductsQuery : SearchPurchasedProductsQuery
{
    /// <summary>
    /// Set by the authorization handler to the signed-in user, never taken from the request.
    /// </summary>
    public string CustomerId { get; set; }
}
