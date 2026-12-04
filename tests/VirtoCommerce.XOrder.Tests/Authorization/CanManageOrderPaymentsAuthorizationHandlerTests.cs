using System.Collections.Generic;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL.DI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using VirtoCommerce.CustomerModule.Core.Services;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Security.Authorization;
using VirtoCommerce.XOrder.Data.Authorization;
using VirtoCommerce.XOrder.Data.Extensions;
using Xunit;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.XOrder.Tests.Authorization;

public class CanManageOrderPaymentsAuthorizationHandlerTests
{
    private const string ScopedOrderUpdate = $"{OrderPermissions.Update}|[{{\"type\":\"OrderSelectedStoreScope\",\"scope\":\"store-1\"}}]";

    private static readonly CustomerOrder Order = new() { Id = "order-1", StoreId = "store-1" };

    private static readonly Dictionary<string, ClaimsPrincipal> UsersByCase = new()
    {
        ["administrator"] = User(new Claim(ClaimTypes.Role, PlatformConstants.Security.SystemRoles.Administrator)),
        ["global order:update"] = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update)),
        ["store-scoped order:update"] = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, ScopedOrderUpdate)),
        ["storefront customer"] = User(),
        ["limited_permissions without order:update"] = User(
            new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update),
            new Claim(PlatformConstants.Security.Claims.LimitedPermissionsClaimType, "order:read")),
    };

    public static TheoryData<string, bool> Users => new()
    {
        { "administrator", true },
        { "global order:update", true },
        { "store-scoped order:update", false },
        { "storefront customer", false },
        { "limited_permissions without order:update", false },
    };

    [Theory]
    [MemberData(nameof(Users))]
    public async Task Handler_DecidesByPermission(string userCase, bool expected)
    {
        var user = UsersByCase[userCase];
        var context = new AuthorizationHandlerContext([new CanManageOrderPaymentsAuthorizationRequirement()], user, Order);

        await new CanManageOrderPaymentsAuthorizationHandler().HandleAsync(context);

        context.HasSucceeded.Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(Users))]
    public async Task RegisteredPipeline_DecidesByPermission(string userCase, bool expected)
    {
        var user = UsersByCase[userCase];
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddSingleton<IAuthorizationHandler, DefaultPermissionAuthorizationHandler>();

        // Dependencies of CanAccessOrderAuthorizationHandler, which AddXOrder registers as well
        services.AddSingleton(Mock.Of<IMemberService>());
        services.AddSingleton(Mock.Of<IOrganizationMembershipSearchService>());
        services.AddSingleton(Mock.Of<ICustomerOrderService>());
        services.AddXOrder(Mock.Of<IGraphQLBuilder>());

        var authorizationService = services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();

        var result = await authorizationService.AuthorizeAsync(user, Order, new CanManageOrderPaymentsAuthorizationRequirement());

        result.Succeeded.Should().Be(expected);
    }

    [Fact]
    public async Task Handler_ResourceIsNotOrder_Fails()
    {
        var user = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update));
        var context = new AuthorizationHandlerContext([new CanManageOrderPaymentsAuthorizationRequirement()], user, new object());

        await new CanManageOrderPaymentsAuthorizationHandler().HandleAsync(context);

        context.HasSucceeded.Should().BeFalse();
    }

    private static ClaimsPrincipal User(params Claim[] extraClaims)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "user-1") };
        claims.AddRange(extraClaims);

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }
}
