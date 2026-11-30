using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.XOrder.Data.Authorization;
using Xunit;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.XOrder.Tests.Authorization;

public class CanChangeOrderStatusAuthorizationHandlerTests
{
    private static readonly CustomerOrder Order = new() { Id = "order-1", StoreId = "store-1" };

    [Fact]
    public async Task Administrator_Succeeds()
    {
        var user = User(new Claim(ClaimTypes.Role, PlatformConstants.Security.SystemRoles.Administrator));

        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user)).Should().BeTrue();
    }

    [Fact]
    public async Task GlobalOrderUpdatePermission_Succeeds()
    {
        var user = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update));

        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user)).Should().BeTrue();
    }

    [Fact]
    public async Task StoreScopedOrderUpdatePermission_FailsByDefault()
    {
        var scopedPermission = $"{OrderPermissions.Update}|[{{\"type\":\"OrderSelectedStoreScope\",\"scope\":\"store-1\"}}]";
        var user = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, scopedPermission));

        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user)).Should().BeFalse();
    }

    [Fact]
    public async Task UserWithoutPermission_Fails()
    {
        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), User())).Should().BeFalse();
    }

    [Fact]
    public async Task LimitedPermissionsWithoutOrderUpdate_Fails()
    {
        var user = User(
            new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update),
            new Claim(PlatformConstants.Security.Claims.LimitedPermissionsClaimType, "order:read"));

        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user)).Should().BeFalse();
    }

    [Fact]
    public async Task DerivedHandler_CanGrantMoreCases()
    {
        (await HandleAsync(new StoreOneManagerHandler(), User())).Should().BeTrue();
    }

    private static async Task<bool> HandleAsync(IAuthorizationHandler handler, ClaimsPrincipal user)
    {
        var context = new AuthorizationHandlerContext([new CanChangeOrderStatusAuthorizationRequirement()], user, Order);
        await handler.HandleAsync(context);

        return context.HasSucceeded;
    }

    private static ClaimsPrincipal User(params Claim[] extraClaims)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "user-1") };
        claims.AddRange(extraClaims);

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private sealed class StoreOneManagerHandler : CanChangeOrderStatusAuthorizationHandler
    {
        protected override Task<bool> CanChangeAnyStatusAsync(ClaimsPrincipal user, CustomerOrder order)
        {
            return Task.FromResult(order.StoreId == "store-1");
        }
    }
}
