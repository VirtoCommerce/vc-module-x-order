using System.Security.Claims;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Security.Authorization;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.XOrder.Data.Authorization;

/// <summary>
/// Succeeds when the user may change the order to any status from the Order.Status list.
/// Users who do not meet it are limited to the storefront status transitions.
/// </summary>
public sealed class CanChangeOrderStatusAuthorizationRequirement : PermissionAuthorizationRequirement
{
    public CanChangeOrderStatusAuthorizationRequirement() : base(OrderPermissions.Update)
    {
    }
}

/// <summary>
/// Default: Administrators and users with the global order:update permission.
/// Override <see cref="CanChangeAnyStatusAsync"/> to grant it in more cases, for example for a store-scoped order:update.
/// </summary>
public class CanChangeOrderStatusAuthorizationHandler : PermissionAuthorizationHandlerBase<CanChangeOrderStatusAuthorizationRequirement>
{
    protected override async Task HandleRequirementAsync(AuthorizationHandlerContext context, CanChangeOrderStatusAuthorizationRequirement requirement)
    {
        await base.HandleRequirementAsync(context, requirement);

        if (!context.HasSucceeded && context.Resource is CustomerOrder order && await CanChangeAnyStatusAsync(context.User, order))
        {
            context.Succeed(requirement);
        }
    }

    /// <summary>
    /// Called when the user has neither the Administrator role nor the global order:update permission.
    /// </summary>
    protected virtual Task<bool> CanChangeAnyStatusAsync(ClaimsPrincipal user, CustomerOrder order)
    {
        return Task.FromResult(false);
    }
}
