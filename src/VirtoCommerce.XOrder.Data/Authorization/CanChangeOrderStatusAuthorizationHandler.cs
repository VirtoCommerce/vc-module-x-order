using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Security.Authorization;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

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
/// <see cref="IAuthorizationHandler"/> registration and register your own handler.
/// </remarks>
public class CanChangeOrderStatusAuthorizationHandler : AuthorizationHandler<CanChangeOrderStatusAuthorizationRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CanChangeOrderStatusAuthorizationRequirement requirement)
    {
        var succeeded = context.Resource is CustomerOrder order &&
            (HasOrderUpdatePermission(context.User) || await CanChangeAnyStatusAsync(context.User, order));

        if (succeeded)
        {
            context.Succeed(requirement);
        }
        else
        {
            context.Fail();
        }
    }

    /// <summary>
    /// True for Administrators and users with the global order:update permission. When the user has the
    /// limited_permissions claim, order:update must be listed in it.
    /// </summary>
    protected virtual bool HasOrderUpdatePermission(ClaimsPrincipal user)
    {
        var limitedPermissionsClaim = user.FindFirstValue(PlatformConstants.Security.Claims.LimitedPermissionsClaimType);
        if (limitedPermissionsClaim != null)
        {
            return limitedPermissionsClaim
                .Split(PlatformConstants.Security.Claims.PermissionClaimTypeDelimiter, StringSplitOptions.RemoveEmptyEntries)
                .Contains(OrderPermissions.Update);
        }

        return user.HasGlobalPermission(OrderPermissions.Update);
    }

    /// <summary>
    /// Called when <see cref="HasOrderUpdatePermission"/> is false. Override to let more users change the order
    /// to any status, for example users with a store-scoped order:update permission.
    /// </summary>
    protected virtual Task<bool> CanChangeAnyStatusAsync(ClaimsPrincipal user, CustomerOrder order)
    {
        return Task.FromResult(false);
    }
}
