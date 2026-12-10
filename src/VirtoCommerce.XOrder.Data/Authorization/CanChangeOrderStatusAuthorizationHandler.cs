using System.Security.Claims;
using System.Threading.Tasks;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Security.Authorization;

namespace VirtoCommerce.XOrder.Data.Authorization;

/// <summary>
/// Met when the user may change the order (the resource) to any status from the Order.Status list.
/// Users who do not meet it are limited to the storefront status transitions.
/// </summary>
/// <remarks>
/// Like <see cref="CanAccessOrderAuthorizationRequirement"/>, the permission name is not a real permission,
/// so the platform's default permission handler succeeds it only for Administrators.
/// <see cref="CanChangeOrderStatusAuthorizationHandler"/> makes the decision for everyone else.
/// </remarks>
public sealed class CanChangeOrderStatusAuthorizationRequirement : PermissionAuthorizationRequirement
{
    public CanChangeOrderStatusAuthorizationRequirement() : base("CanChangeOrderStatus")
    {
    }
}

/// <summary>
/// Decides <see cref="CanChangeOrderStatusAuthorizationRequirement"/>. It succeeds for Administrators and users
/// with the global order:update permission, and for the cases <see cref="CanChangeAnyStatusAsync"/> adds;
/// otherwise it fails the requirement, so no other handler can succeed it.
/// </summary>
/// <remarks>
/// To change the rule, derive from this handler and override its methods, or remove its
/// <see cref="Microsoft.AspNetCore.Authorization.IAuthorizationHandler"/> registration and register your own handler.
/// </remarks>
public class CanChangeOrderStatusAuthorizationHandler : OrderUpdatePermissionAuthorizationHandler<CanChangeOrderStatusAuthorizationRequirement>
{
    protected override Task<bool> HasExtraAccessAsync(ClaimsPrincipal user, CustomerOrder order)
    {
        return CanChangeAnyStatusAsync(user, order);
    }

    /// <summary>
    /// Called when <see cref="OrderUpdatePermissionAuthorizationHandler{TRequirement}.HasOrderUpdatePermission"/> is false.
    /// Override to let more users change the order to any status, for example users with a store-scoped order:update permission.
    /// </summary>
    protected virtual Task<bool> CanChangeAnyStatusAsync(ClaimsPrincipal user, CustomerOrder order)
    {
        return Task.FromResult(false);
    }
}
