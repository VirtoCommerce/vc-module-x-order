using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Security;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.XOrder.Data.Authorization;

/// <summary>
/// Base for requirements that separate order managers from storefront callers. It succeeds for Administrators
/// and users with the global order:update permission, and for the cases <see cref="HasExtraAccessAsync"/> adds;
/// otherwise it fails the requirement, so no other handler can succeed it.
/// </summary>
/// <typeparam name="TRequirement">The requirement this handler decides. The resource must be a <see cref="CustomerOrder"/>.</typeparam>
public abstract class OrderUpdatePermissionAuthorizationHandler<TRequirement> : AuthorizationHandler<TRequirement>
    where TRequirement : IAuthorizationRequirement
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, TRequirement requirement)
    {
        var succeeded = context.Resource is CustomerOrder order &&
            (HasOrderUpdatePermission(context.User) || await HasExtraAccessAsync(context.User, order));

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
    /// Called when <see cref="HasOrderUpdatePermission"/> is false. Override to succeed the requirement for more users,
    /// for example users with a store-scoped order:update permission.
    /// </summary>
    protected virtual Task<bool> HasExtraAccessAsync(ClaimsPrincipal user, CustomerOrder order)
    {
        return Task.FromResult(false);
    }
}
