using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using Moq;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Services;
using VirtoCommerce.XOrder.Data.Commands;
using Xunit;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;
using OrderStatus = VirtoCommerce.OrdersModule.Core.ModuleConstants.CustomerOrderStatus;

namespace VirtoCommerce.XOrder.Tests.Handlers;

public class ChangeOrderStatusCommandHandlerTests
{
    private const string OrderId = "order-1";

    private readonly Mock<ICustomerOrderAggregateRepository> _aggregateRepositoryMock = new();
    private readonly Mock<ICustomerOrderService> _orderServiceMock = new();
    private readonly Mock<ISettingsManager> _settingsManagerMock = new();

    public ChangeOrderStatusCommandHandlerTests()
    {
        _settingsManagerMock
            .Setup(x => x.GetObjectSettingAsync(OrderSettings.OrderStatus.Name, null, null))
            .ReturnsAsync(new ObjectSettingEntry(OrderSettings.OrderStatus));
    }

    [Theory]
    [InlineData(OrderStatus.New)]
    [InlineData(OrderStatus.Pending)]
    public async Task Handle_StorefrontCaller_CanCancelNewOrPendingOrder(string currentStatus)
    {
        var order = SetupOrder(currentStatus);

        var result = await CreateHandler().Handle(Command(OrderStatus.Cancelled), CancellationToken.None);

        result.Should().BeTrue();
        order.Status.Should().Be(OrderStatus.Cancelled);
        VerifySaved(Times.Once());
    }

    [Theory]
    [InlineData(OrderStatus.New, OrderStatus.Completed)]
    [InlineData(OrderStatus.New, OrderStatus.ReadyToSend)]
    [InlineData(OrderStatus.Processing, OrderStatus.Cancelled)]
    [InlineData(OrderStatus.Cancelled, OrderStatus.New)]
    public async Task Handle_StorefrontCaller_OtherTransitionsAreRejected(string currentStatus, string newStatus)
    {
        var order = SetupOrder(currentStatus);

        var act = () => CreateHandler().Handle(Command(newStatus), CancellationToken.None);

        await act.Should().ThrowAsync<ExecutionError>();
        order.Status.Should().Be(currentStatus);
        VerifySaved(Times.Never());
    }

    [Theory]
    [InlineData("Unknown status")]
    [InlineData("Shipped")]
    [InlineData("completed")]
    [InlineData("")]
    [InlineData(null)]
    public async Task Handle_StatusNotInList_IsRejectedForAnyCaller(string newStatus)
    {
        var order = SetupOrder(OrderStatus.New);

        var act = () => CreateHandler().Handle(Command(newStatus, restrictToStorefrontTransitions: false), CancellationToken.None);

        await act.Should().ThrowAsync<ExecutionError>();
        order.Status.Should().Be(OrderStatus.New);
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Handle_OrderManager_CanSetAnyStatusFromList()
    {
        var order = SetupOrder(OrderStatus.New);

        var result = await CreateHandler().Handle(Command(OrderStatus.Completed, restrictToStorefrontTransitions: false), CancellationToken.None);

        result.Should().BeTrue();
        order.Status.Should().Be(OrderStatus.Completed);
        VerifySaved(Times.Once());
    }

    [Fact]
    public async Task Handle_CustomStatusAddedToDictionary_IsAccepted()
    {
        const string customStatus = "Awaiting approval";
        var setting = new ObjectSettingEntry(OrderSettings.OrderStatus)
        {
            AllowedValues = [.. OrderSettings.OrderStatus.AllowedValues, customStatus],
        };
        _settingsManagerMock
            .Setup(x => x.GetObjectSettingAsync(OrderSettings.OrderStatus.Name, null, null))
            .ReturnsAsync(setting);
        var order = SetupOrder(OrderStatus.New);

        await CreateHandler().Handle(Command(customStatus, restrictToStorefrontTransitions: false), CancellationToken.None);

        order.Status.Should().Be(customStatus);
    }

    [Fact]
    public async Task Handle_SameStatus_DoesNotSave()
    {
        SetupOrder(OrderStatus.New);

        var result = await CreateHandler().Handle(Command(OrderStatus.New), CancellationToken.None);

        result.Should().BeTrue();
        VerifySaved(Times.Never());
    }

    [Fact]
    public async Task Handle_DirectSenderWithDefaultCommand_CanSetAnyStatusFromList()
    {
        var order = SetupOrder(OrderStatus.New);

        await CreateHandler().Handle(new ChangeOrderStatusCommand { OrderId = OrderId, Status = OrderStatus.Completed }, CancellationToken.None);

        order.Status.Should().Be(OrderStatus.Completed);
        VerifySaved(Times.Once());
    }

    [Fact]
    public async Task Handle_StatusSettingNotFound_UsesDefaultStatusList()
    {
        _settingsManagerMock
            .Setup(x => x.GetObjectSettingAsync(OrderSettings.OrderStatus.Name, null, null))
            .ReturnsAsync((ObjectSettingEntry)null);
        var order = SetupOrder(OrderStatus.New);

        await CreateHandler().Handle(Command(OrderStatus.Cancelled), CancellationToken.None);
        var act = () => CreateHandler().Handle(Command("Unknown status", restrictToStorefrontTransitions: false), CancellationToken.None);

        order.Status.Should().Be(OrderStatus.Cancelled);
        await act.Should().ThrowAsync<ExecutionError>();
    }

    [Fact]
    public async Task Handle_OrderNotFound_Throws()
    {
        var act = () => CreateHandler().Handle(Command(OrderStatus.Cancelled), CancellationToken.None);

        await act.Should().ThrowAsync<ExecutionError>();
        VerifySaved(Times.Never());
    }

    private ChangeOrderStatusCommandHandler CreateHandler()
    {
        return new ChangeOrderStatusCommandHandler(_orderServiceMock.Object, _aggregateRepositoryMock.Object, _settingsManagerMock.Object);
    }

    private static ChangeOrderStatusCommand Command(string status, bool restrictToStorefrontTransitions = true)
    {
        return new ChangeOrderStatusCommand { OrderId = OrderId, Status = status, RestrictToStorefrontTransitions = restrictToStorefrontTransitions };
    }

    private CustomerOrder SetupOrder(string status)
    {
        var order = new CustomerOrder { Id = OrderId, Status = status };
        var aggregate = new CustomerOrderAggregate(null, null);
        aggregate.GrabCustomerOrder(order, null, null, null);

        _aggregateRepositoryMock
            .Setup(x => x.GetOrderByIdAsync(OrderId))
            .ReturnsAsync(aggregate);

        return order;
    }

    private void VerifySaved(Times times)
    {
        _orderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), times);
    }
}
