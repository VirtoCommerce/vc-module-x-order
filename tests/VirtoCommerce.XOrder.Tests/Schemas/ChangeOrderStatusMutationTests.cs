using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using GraphQL.Execution;
using GraphQL.Types;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Moq;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Data.Schemas;
using Xunit;
using OrderPermissions = VirtoCommerce.OrdersModule.Core.ModuleConstants.Security.Permissions;

namespace VirtoCommerce.XOrder.Tests.Schemas;

public class ChangeOrderStatusMutationTests
{
    private const string OrderId = "order-1";

    private readonly Mock<IUserManagerCore> _userManagerCoreMock = new();
    private readonly Mock<IMediator> _mediatorMock = new();
    private ChangeOrderStatusCommand _sentCommand;

    public ChangeOrderStatusMutationTests()
    {
        _mediatorMock
            .Setup(x => x.Send(It.IsAny<IRequest<bool>>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<bool>, CancellationToken>((request, _) => _sentCommand = request as ChangeOrderStatusCommand)
            .ReturnsAsync(true);
    }

    [Fact]
    public async Task ChangeOrderStatus_RequiresSignedInUser()
    {
        await ResolveAsync(Buyer());

        _userManagerCoreMock.Verify(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), false), Times.Once);
        _userManagerCoreMock.Verify(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), true), Times.Never);
    }

    [Fact]
    public async Task ChangeOrderStatus_AnonymousUserRejected_CommandNotSent()
    {
        _userManagerCoreMock
            .Setup(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), false))
            .ThrowsAsync(new ExecutionError("Anonymous access denied"));

        var act = () => ResolveAsync(new ClaimsPrincipal(new ClaimsIdentity()));

        await act.Should().ThrowAsync<ExecutionError>();
        _sentCommand.Should().BeNull();
    }

    [Fact]
    public async Task ChangeOrderStatus_Buyer_GetsStorefrontTransitions()
    {
        await ResolveAsync(Buyer());

        _sentCommand.Should().NotBeNull();
        _sentCommand.AllowAnyTransition.Should().BeFalse();
    }

    [Fact]
    public async Task ChangeOrderStatus_Buyer_CannotSetAllowAnyTransitionFromInput()
    {
        await ResolveAsync(Buyer(), allowAnyTransitionInInput: true);

        _sentCommand.AllowAnyTransition.Should().BeFalse();
    }

    [Fact]
    public async Task ChangeOrderStatus_UserWithGlobalOrderUpdate_CanSetAnyStatus()
    {
        await ResolveAsync(Buyer(new Claim(PlatformConstants.Security.Claims.PermissionClaimType, OrderPermissions.Update)));

        _sentCommand.AllowAnyTransition.Should().BeTrue();
    }

    [Fact]
    public async Task ChangeOrderStatus_Administrator_CanSetAnyStatus()
    {
        await ResolveAsync(Buyer(new Claim(ClaimTypes.Role, PlatformConstants.Security.SystemRoles.Administrator)));

        _sentCommand.AllowAnyTransition.Should().BeTrue();
    }

    private static ClaimsPrincipal Buyer(params Claim[] extraClaims)
    {
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "user-1") };
        claims.AddRange(extraClaims);

        return new ClaimsPrincipal(new ClaimsIdentity(claims, "Bearer"));
    }

    private async Task<object> ResolveAsync(ClaimsPrincipal principal, bool allowAnyTransitionInInput = false)
    {
        var field = BuildSchema().Mutation.Fields.First(x => x.Name == "changeOrderStatus");

        var command = new ChangeOrderStatusCommand
        {
            OrderId = OrderId,
            Status = "Cancelled",
            AllowAnyTransition = allowAnyTransitionInInput,
        };

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(x => x.GetService(typeof(IMediator))).Returns(_mediatorMock.Object);

        var contextMock = new Mock<IResolveFieldContext>();
        contextMock.Setup(x => x.Arguments).Returns(new Dictionary<string, ArgumentValue>
        {
            [OrderSchema._commandName] = new(command, ArgumentSource.Literal),
        });
        contextMock.Setup(x => x.UserContext).Returns(new GraphQLUserContext(principal));
        contextMock.Setup(x => x.RequestServices).Returns(serviceProviderMock.Object);

        return await field.Resolver!.ResolveAsync(contextMock.Object);
    }

    private OrderSchema BuildSchemaBuilder()
    {
        var orderServiceMock = new Mock<ICustomerOrderService>();
        orderServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains(OrderId)), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new CustomerOrder { Id = OrderId }]);

        var authorizationServiceMock = new Mock<IAuthorizationService>();
        authorizationServiceMock
            .Setup(x => x.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object>(), It.IsAny<IEnumerable<IAuthorizationRequirement>>()))
            .ReturnsAsync(AuthorizationResult.Success());

        return new OrderSchema(
            Mock.Of<ICurrencyService>(),
            authorizationServiceMock.Object,
            orderServiceMock.Object,
            _userManagerCoreMock.Object);
    }

    private ISchema BuildSchema()
    {
        var schema = new Schema { Query = new ObjectGraphType(), Mutation = new ObjectGraphType() };
        BuildSchemaBuilder().Build(schema);

        return schema;
    }
}
