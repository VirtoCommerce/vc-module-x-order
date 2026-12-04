using VirtoCommerce.Platform.Security.Authorization;

namespace VirtoCommerce.XOrder.Data.Authorization;

/// <summary>
/// Met when the user may manage the payments of the order (the resource) without the storefront payment rules:
/// set the amount, fee, currency and outer id, and change payments that are already processed or belong to a closed order.
/// </summary>
/// <remarks>
/// Like <see cref="CanAccessOrderAuthorizationRequirement"/>, the permission name is not a real permission,
/// so the platform's default permission handler succeeds it only for Administrators.
/// <see cref="CanManageOrderPaymentsAuthorizationHandler"/> makes the decision for everyone else.
/// </remarks>
public sealed class CanManageOrderPaymentsAuthorizationRequirement : PermissionAuthorizationRequirement
{
    public CanManageOrderPaymentsAuthorizationRequirement() : base("CanManageOrderPayments")
    {
    }
}

/// <summary>
/// Decides <see cref="CanManageOrderPaymentsAuthorizationRequirement"/>: Administrators and users with the global
/// order:update permission. Derive from it and override its methods to change the rule.
/// </summary>
public class CanManageOrderPaymentsAuthorizationHandler : OrderUpdatePermissionAuthorizationHandler<CanManageOrderPaymentsAuthorizationRequirement>
{
}
