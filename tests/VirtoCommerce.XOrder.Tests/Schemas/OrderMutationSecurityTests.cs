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
using VirtoCommerce.CartModule.Core.Model;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.CustomerModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XCart.Core;
using VirtoCommerce.XCart.Core.Queries;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Data.Authorization;
using VirtoCommerce.XOrder.Data.Schemas;
using Xunit;
using Store = VirtoCommerce.StoreModule.Core.Model.Store;

namespace VirtoCommerce.XOrder.Tests.Schemas;

public class OrderMutationSecurityTests
{
    private const string OrderId = "order-1";
    private const string CartId = "cart-1";

    private readonly CustomerOrder _order = new() { Id = OrderId };
    private readonly Mock<IAuthorizationService> _authorizationServiceMock = new();
    private readonly Mock<IMediator> _mediatorMock = new();
    private readonly Mock<IDistributedLock> _distributedLockMock = new();
    private readonly List<string> _events = [];
    private AddOrUpdateOrderPaymentCommand _sentPaymentCommand;

    public OrderMutationSecurityTests()
    {
        var cartAggregate = new CartAggregate(null, null, null, null, null, null, null, null, null, null, null, null);
        cartAggregate.GrabCart(new ShoppingCart { Id = CartId, CustomerId = "user-1" }, new Store { Settings = [] }, new Contact(), new Currency());

        _mediatorMock
            .Setup(x => x.Send(It.IsAny<IRequest<CartAggregate>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((IRequest<CartAggregate> request, CancellationToken _) => request is GetCartByIdQuery ? cartAggregate : null);

        _mediatorMock
            .Setup(x => x.Send(It.IsAny<IRequest<CustomerOrderAggregate>>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<CustomerOrderAggregate>, CancellationToken>((request, _) =>
            {
                _events.Add($"send:{request.GetType().Name}");
                _sentPaymentCommand = request as AddOrUpdateOrderPaymentCommand ?? _sentPaymentCommand;
            })
            .ReturnsAsync(new CustomerOrderAggregate(null, null).GrabCustomerOrder(new CustomerOrder { Id = OrderId }, null, null, null));

        _mediatorMock
            .Setup(x => x.Send(It.IsAny<IRequest<AuthorizePaymentResult>>(), It.IsAny<CancellationToken>()))
            .Callback<IRequest<AuthorizePaymentResult>, CancellationToken>((request, _) => _events.Add($"send:{request.GetType().Name}"))
            .ReturnsAsync(new AuthorizePaymentResult { IsSuccess = true });

        var lockHandleMock = new Mock<IDistributedLockHandle>();
        lockHandleMock.Setup(x => x.DisposeAsync()).Callback(() => _events.Add("release")).Returns(ValueTask.CompletedTask);

        _distributedLockMock
            .Setup(x => x.AcquireAsync(It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .Callback<string, TimeSpan?, CancellationToken>((resource, _, _) => _events.Add($"acquire:{resource}"))
            .ReturnsAsync(lockHandleMock.Object);

        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: true);
        SetupRequirement<CanManageOrderPaymentsAuthorizationRequirement>(succeeded: false);
    }

    [Fact]
    public async Task AddOrUpdateOrderPayment_RequirementNotMet_GetsStorefrontRules()
    {
        await ResolveAsync("addOrUpdateOrderPayment", NewPaymentCommand(restrictInInput: false));

        _sentPaymentCommand.Should().NotBeNull();
        _sentPaymentCommand.RestrictToStorefrontRules.Should().BeTrue();
    }

    [Fact]
    public async Task AddOrUpdateOrderPayment_RequirementMet_ManagesPaymentsFreely()
    {
        SetupRequirement<CanManageOrderPaymentsAuthorizationRequirement>(succeeded: true);

        await ResolveAsync("addOrUpdateOrderPayment", NewPaymentCommand(restrictInInput: true));

        _sentPaymentCommand.RestrictToStorefrontRules.Should().BeFalse();
        _authorizationServiceMock.Verify(x => x.AuthorizeAsync(
            It.IsAny<ClaimsPrincipal>(),
            _order,
            It.Is<IEnumerable<IAuthorizationRequirement>>(r => r.Single() is CanManageOrderPaymentsAuthorizationRequirement)), Times.Once);
    }

    [Fact]
    public async Task AddOrUpdateOrderPayment_ChangesPaymentUnderOrderLock()
    {
        await ResolveAsync("addOrUpdateOrderPayment", NewPaymentCommand(restrictInInput: false));

        _events.Should().Equal(
            $"acquire:{nameof(AddOrUpdateOrderPaymentCommand)}:{OrderId}",
            $"send:{nameof(AddOrUpdateOrderPaymentCommand)}",
            "release");
    }

    [Theory]
    [InlineData(OrderId)]
    [InlineData("ORDER-1")]
    public async Task AuthorizePayment_ChargesUnderTheSameLockAsPaymentChanges(string postedOrderId)
    {
        await ResolveAsync("authorizePayment", new AuthorizePaymentCommand { OrderId = postedOrderId, PaymentId = "payment-1" });

        _events.Should().Equal(
            $"acquire:{nameof(AddOrUpdateOrderPaymentCommand)}:{OrderId}",
            $"send:{nameof(AuthorizePaymentCommand)}",
            "release");
    }

    [Fact]
    public async Task AuthorizePayment_NoAccessToOrder_NoLockAndNoCharge()
    {
        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: false);

        var act = () => ResolveAsync("authorizePayment", new AuthorizePaymentCommand { OrderId = OrderId, PaymentId = "payment-1" });

        await act.Should().ThrowAsync<ExecutionError>();
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task AddOrUpdateOrderPayment_NoAccessToOrder_CommandNotSent()
    {
        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: false);

        var act = () => ResolveAsync("addOrUpdateOrderPayment", NewPaymentCommand(restrictInInput: false));

        await act.Should().ThrowAsync<ExecutionError>();
        _sentPaymentCommand.Should().BeNull();
    }

    [Fact]
    public async Task CreateOrderFromCart_CreatesOrderUnderCartLock()
    {
        await ResolveAsync("createOrderFromCart", new CreateOrderFromCartCommand(CartId));

        _events.Should().Equal(
            $"acquire:{nameof(CreateOrderFromCartCommand)}:{CartId}",
            $"send:{nameof(CreateOrderFromCartCommand)}",
            "release");
    }

    [Fact]
    public async Task CreateOrderFromCart_NoAccessToCart_NoLockAndNoOrder()
    {
        SetupRequirement<CanAccessOrderAuthorizationRequirement>(succeeded: false);

        var act = () => ResolveAsync("createOrderFromCart", new CreateOrderFromCartCommand(CartId));

        await act.Should().ThrowAsync<ExecutionError>();
        _events.Should().BeEmpty();
    }

    private static AddOrUpdateOrderPaymentCommand NewPaymentCommand(bool restrictInInput)
    {
        return new AddOrUpdateOrderPaymentCommand
        {
            OrderId = OrderId,
            Payment = new ExpOrderPayment { PaymentGatewayCode = new Optional<string>("Method", isSpecified: true) },
            RestrictToStorefrontRules = restrictInInput,
        };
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

    private async Task<object> ResolveAsync(string fieldName, object command)
    {
        var field = BuildSchema().Mutation.Fields.First(x => x.Name == fieldName);

        var serviceProviderMock = new Mock<IServiceProvider>();
        serviceProviderMock.Setup(x => x.GetService(typeof(IMediator))).Returns(_mediatorMock.Object);
        serviceProviderMock.Setup(x => x.GetService(typeof(IDistributedLock))).Returns(_distributedLockMock.Object);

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

    private Schema BuildSchema()
    {
        var orderServiceMock = new Mock<ICustomerOrderService>();
        orderServiceMock
            .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains(OrderId, StringComparer.OrdinalIgnoreCase)), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([_order]);

        var schemaBuilder = new OrderSchema(
            Mock.Of<ICurrencyService>(),
            _authorizationServiceMock.Object,
            orderServiceMock.Object,
            Mock.Of<IUserManagerCore>());

        var schema = new Schema { Query = new ObjectGraphType(), Mutation = new ObjectGraphType() };
        schemaBuilder.Build(schema);

        return schema;
    }
}
