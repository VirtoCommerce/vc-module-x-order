using Microsoft.AspNetCore.Http;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Security;

namespace VirtoCommerce.XOrder.Data.Middlewares;

/// <summary>
/// Decides whose purchase history a catalog request may read: the signed-in user's own, or anyone's for an Administrator.
/// The user id of a catalog query can come from a request argument, so it is never trusted on its own.
/// </summary>
internal static class PurchasedProductsAccess
{
    public static bool CanReadPurchasedProducts(IHttpContextAccessor httpContextAccessor, string userId)
    {
        var user = httpContextAccessor?.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated != true || string.IsNullOrEmpty(userId))
        {
            return false;
        }

        return userId == user.GetUserId() || user.IsInRole(PlatformConstants.Security.SystemRoles.Administrator);
    }
}
