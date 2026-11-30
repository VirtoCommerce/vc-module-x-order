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
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Data.Authorization;
using VirtoCommerce.XOrder.Data.Schemas;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Schemas;

public class ChangeOrderStatusMutationTests
{
    private const string OrderId = "order-1";

    private readonly CustomerOrder _order = new() { Id = OrderId };
    private readonly Mock<IUserManagerCore> _userManagerCoreMock = new();
    private readonly Mock<IAuthorizationService> _authorizationServiceMock = new();
    private readonly Mock<IMediator> _mediatorMock = new();
    private ChangeOrderStatusCommand _sentCommand;

    public ChangeOrderStatusMutationTests()
    {
        _mediatorMock
            .Setup(x => x.Send(It.IsAny<IRequest<bool>>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<bool>, CancellationToken>((request, _) => _sentCommand = request as ChangeOrderStatusCommand)
            .ReturnsAsync(true);

        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: true);
        SetupRequirement<CanChangeOrderStatusAuthorizationRequirement>(succeeded: false);
    }

    [Fact]
    public async Task ChangeOrderStatus_RequiresSignedInUser()
    {
        await ResolveAsync();

        _userManagerCoreMock.Verify(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), false), Times.Once);
        _userManagerCoreMock.Verify(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), true), Times.Never);
    }

    [Fact]
    public async Task ChangeOrderStatus_AnonymousUserRejected_CommandNotSent()
    {
        _userManagerCoreMock
            .Setup(x => x.CheckCurrentUserState(It.IsAny<IResolveFieldContext>(), false))
            .ThrowsAsync(new ExecutionError("Anonymous access denied"));

        var act = () => ResolveAsync();

        await act.Should().ThrowAsync<ExecutionError>();
        _sentCommand.Should().BeNull();
    }

    [Fact]
    public async Task ChangeOrderStatus_NoAccessToOrder_CommandNotSent()
    {
        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: false);

        var act = () => ResolveAsync();

        await act.Should().ThrowAsync<ExecutionError>();
        _sentCommand.Should().BeNull();
    }

    [Fact]
    public async Task ChangeOrderStatus_RequirementNotMet_GetsStorefrontTransitions()
    {
        await ResolveAsync();

        _sentCommand.Should().NotBeNull();
        _sentCommand.RestrictToStorefrontTransitions.Should().BeTrue();
    }

    [Fact]
    public async Task ChangeOrderStatus_RequirementNotMet_InputCannotLiftRestriction()
    {
        await ResolveAsync(restrictInInput: false);

        _sentCommand.RestrictToStorefrontTransitions.Should().BeTrue();
    }

    [Fact]
    public async Task ChangeOrderStatus_RequirementMet_CanSetAnyStatus()
    {
        SetupRequirement<CanChangeOrderStatusAuthorizationRequirement>(succeeded: true);

        await ResolveAsync();

        _sentCommand.RestrictToStorefrontTransitions.Should().BeFalse();
        _authorizationServiceMock.Verify(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(),
            _order,
            It.Is<IEnumerable<IAuthorizationRequirement>>(r => r.Single() is CanChangeOrderStatusAuthorizationRequirement)), Times.Once);
    }

    private void SetupRequirement<TRequirement>(bool succeeded)
        where TRequirement : IAuthorizationRequirement
    {
        _authorizationServiceMock
            .Setup(x => x.AuthorizeAsync(
                It.IsAny<ClaimsPrincipal>(),
                It.IsAny<object>(),
                It.Is<IEnumerable<IAuthorizationRequirement>>(r => r.Single() is TRequirement)))
            .ReturnsAsync(succeeded ? AuthorizationResult.Success() : AuthorizationResult.Failed());
    }

    private async Task<object> ResolveAsync(bool restrictInInput = false)
    {
        var field = BuildSchema().Mutation.Fields.First(x => x.Name == "changeOrderStatus");

        var command = new ChangeOrderStatusCommand
        {
            OrderId = OrderId,
            Status = "Cancelled",
            RestrictToStorefrontTransitions = restrictInInput,
        };

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(x => x.GetService(typeof(IMediator))).Returns(_mediatorMock.Object);

        var principal = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "user-1")], "Bearer"));

        var contextMock = new Mock<IResolveFieldContext>();
        contextMock.Setup(x => x.Arguments).Returns(new Dictionary<string, ArgumentValue>
        {
            [OrderSchema._commandName] = new(command, ArgumentSource.Literal),
        });
        contextMock.Setup(x => x.UserContext).Returns(new GraphQLUserContext(principal));
        contextMock.Setup(x => x.RequestServices).Returns(serviceProviderMock.Object);

        return await field.Resolver!.ResolveAsync(contextMock.Object);
    }

    private ISchema BuildSchema()
    {
        var orderServiceMock = new Mock<ICustomerOrderService>();
        orderServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains(OrderId)), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([_order]);

        var schemaBuilder = new OrderSchema(
            _mediatorMock.Object,
            Mock.Of<ICurrencyService>(),
            _authorizationServiceMock.Object,
            orderServiceMock.Object,
            _userManagerCoreMock.Object);

        var schema = new Schema { Query = new ObjectGraphType(), Mutation = new ObjectGraphType() };
        schemaBuilder.Build(schema);

        return schema;
    }
}
