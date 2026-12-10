using System.Collections.Generic;
using System.Linq;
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

public class CanChangeOrderStatusAuthorizationHandlerTests
{
    private const string ScopedOrderUpdate = $"{OrderPermissions.Update}|[{{\"type\":\"OrderSelectedStoreScope\",\"scope\":\"store-1\"}}]";

    private static readonly CustomerOrder Order = new() { Id = "order-1", StoreId = "store-1" };

    public static IEnumerable<object[]> Users =>
    [
        ["administrator", User(new Claim(ClaimTypes.Role, PlatformConstants.Security.SystemRoles.Administrator)), true],
        ["global order:update", User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update)), true],
        ["store-scoped order:update", User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, ScopedOrderUpdate)), false],
        ["no permission", User(), false],
        ["limited_permissions without order:update", User(
            new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update),
            new Claim(PlatformConstants.Security.Claims.LimitedPermissionsClaimType, "order:read")), false],
        ["limited_permissions with order:update", User(
            new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update),
            new Claim(PlatformConstants.Security.Claims.LimitedPermissionsClaimType, "order:read;order:update")), true],
    ];

    [Theory]
    [MemberData(nameof(Users))]
    public async Task Handler_DecidesByPermission(string _, ClaimsPrincipal user, bool expected)
    {
        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user, Order)).Should().Be(expected);
    }

    [Theory]
    [MemberData(nameof(Users))]
    public async Task RegisteredPipeline_DecidesByPermission(string _, ClaimsPrincipal user, bool expected)
    {
        var authorizationService = BuildAuthorizationService();

        var result = await authorizationService.AuthorizeAsync(user, Order, new CanChangeOrderStatusAuthorizationRequirement());

        result.Succeeded.Should().Be(expected);
    }

    [Fact]
    public async Task Handler_ResourceIsNotOrder_Fails()
    {
        var user = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update));

        (await HandleAsync(new CanChangeOrderStatusAuthorizationHandler(), user, new object())).Should().BeFalse();
    }

    [Fact]
    public async Task DerivedHandler_CanGrantMoreCases()
    {
        (await HandleAsync(new StoreOneManagerHandler(), User(), Order)).Should().BeTrue();
    }

    [Fact]
    public async Task ReplacedHandler_CanRestrictTheRule()
    {
        // The platform's default permission handler must not succeed the requirement on its own,
        // so a project that replaces the x-order handler can also narrow the rule.
        var authorizationService = BuildAuthorizationService(services =>
        {
            var registration = services.Single(x => x.ImplementationType == typeof(CanChangeOrderStatusAuthorizationHandler));
            services.Remove(registration);
            services.AddSingleton<IAuthorizationHandler, NoOrderManagersHandler>();
        });
        var user = User(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update));

        var result = await authorizationService.AuthorizeAsync(user, Order, new CanChangeOrderStatusAuthorizationRequirement());

        result.Succeeded.Should().BeFalse();
    }

    private static IAuthorizationService BuildAuthorizationService(System.Action<IServiceCollection> configure = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorizationCore();
        services.AddSingleton<IAuthorizationHandler, DefaultPermissionAuthorizationHandler>();

        // Dependencies of CanAccessOrderAuthorizationHandler, which AddXOrder registers as well
        services.AddSingleton(Mock.Of<IMemberService>());
        services.AddSingleton(Mock.Of<IOrganizationMembershipSearchService>());
        services.AddSingleton(Mock.Of<ICustomerOrderService>());

        services.AddXOrder(Mock.Of<IGraphQLBuilder>());
        configure?.Invoke(services);

        return services.BuildServiceProvider().GetRequiredService<IAuthorizationService>();
    }

    private static async Task<bool> HandleAsync(IAuthorizationHandler handler, ClaimsPrincipal user, object resource)
    {
        var context = new AuthorizationHandlerContext([new CanChangeOrderStatusAuthorizationRequirement()], user, resource);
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

    private sealed class NoOrderManagersHandler : CanChangeOrderStatusAuthorizationHandler
    {
        protected override bool HasOrderUpdatePermission(ClaimsPrincipal user)
        {
            return false;
        }
    }
}
