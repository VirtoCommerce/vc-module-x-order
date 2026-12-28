using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AutoFixture;
using FluentAssertions;
using GraphQL;
using Moq;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.Search;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Core.Services;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Services;
using VirtoCommerce.XOrder.Data.Commands;
using VirtoCommerce.XOrder.Data.Services;
using VirtoCommerce.XOrder.Tests.Helpers;
using VirtoCommerce.XOrder.Tests.Helpers.Stubs;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Handlers
{
    public class AddOrUpdateOrderPaymentCommandHandlerTests : CustomerOrderMockHelper
    {
        private const string PaymentId = "payment-1";
        private const string OldGatewayCode = "OldMethod";
        private const string NewGatewayCode = "NewMethod";

        private const string CardGatewayCode = "CardMethod";

        private readonly Mock<ICustomerOrderService> _customerOrderServiceMock = new();
        private StoredPaymentRequirement _requirement = StoredPaymentRequirement.NotRequired;

        [Fact]
        public async Task Handle_RequestWithPayments_AllPaymentFieldsMapped()
        {
            // Arrange
            var payment = _fixture.Create<ExpOrderPayment>();

            var orderAggregate = GetOrderAggregate();
            orderAggregate.Order.InPayments.Clear();

            var request = new AddOrUpdateOrderPaymentCommand
            {
                Payment = payment,
                OrderId = orderAggregate.Order.Id,
            };
            var handler = GetHandler(orderAggregate, new StubPaymentMethod(payment.PaymentGatewayCode.Value));

            // Act
            var aggregate = await handler.Handle(request, CancellationToken.None);

            // Assert
            aggregate.Order.InPayments.Should().ContainSingle(x => x.Id == payment.Id.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.OuterId == payment.OuterId.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.GatewayCode == payment.PaymentGatewayCode.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.Currency == payment.Currency.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.Price == payment.Price.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.Sum == payment.Amount.Value);
            aggregate.Order.InPayments.Should().ContainSingle(x => x.BillingAddress != null);
        }

        [Theory]
        [InlineData("amount")]
        [InlineData("price")]
        [InlineData("currency")]
        [InlineData("outerId")]
        public async Task Handle_Storefront_ServerOwnedFieldInInput_Rejected(string field)
        {
            var input = new ExpOrderPayment { Id = Specified(PaymentId) };
            switch (field)
            {
                case "amount":
                    input.Amount = Specified(0.01m);
                    break;
                case "price":
                    input.Price = Specified(-500m);
                    break;
                case "currency":
                    input.Currency = Specified("JPY");
                    break;
                default:
                    input.OuterId = Specified("another-transaction");
                    break;
            }

            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var act = () => Handle(orderAggregate, input);

            await act.Should().ThrowAsync<ExecutionError>();
            orderAggregate.Order.InPayments.Single().Sum.Should().Be(100m);
            _customerOrderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), Times.Never);
        }

        [Theory]
        [InlineData(PaymentStatus.Paid)]
        [InlineData(PaymentStatus.Authorized)]
        [InlineData(PaymentStatus.Refunded)]
        [InlineData(PaymentStatus.Voided)]
        [InlineData(PaymentStatus.Cancelled)]
        public async Task Handle_Storefront_ProcessedPayment_Rejected(PaymentStatus status)
        {
            var orderAggregate = GetOrderWithPayment(status);

            var act = () => Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(NewGatewayCode) });

            await act.Should().ThrowAsync<ExecutionError>();
            orderAggregate.Order.InPayments.Single().GatewayCode.Should().Be(OldGatewayCode);
            _customerOrderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), Times.Never);
        }

        [Theory]
        [InlineData("Cancelled", false)]
        [InlineData("Completed", false)]
        [InlineData("New", true)]
        public async Task Handle_Storefront_ClosedOrder_Rejected(string orderStatus, bool isCancelled)
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);
            orderAggregate.Order.Status = orderStatus;
            orderAggregate.Order.IsCancelled = isCancelled;

            var editExisting = () => Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(NewGatewayCode) });
            var addNew = () => Handle(orderAggregate, new ExpOrderPayment { PaymentGatewayCode = Specified(NewGatewayCode) });

            await editExisting.Should().ThrowAsync<ExecutionError>();
            await addNew.Should().ThrowAsync<ExecutionError>();
            orderAggregate.Order.InPayments.Should().ContainSingle();
        }

        [Fact]
        public async Task Handle_Storefront_UnknownPaymentId_Rejected()
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var act = () => Handle(orderAggregate, new ExpOrderPayment { Id = Specified("payment-of-another-order"), PaymentGatewayCode = Specified(NewGatewayCode) });

            await act.Should().ThrowAsync<ExecutionError>();
            orderAggregate.Order.InPayments.Should().ContainSingle();
        }

        [Fact]
        public async Task Handle_Storefront_TooManyPayments_Rejected()
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);
            for (var i = orderAggregate.Order.InPayments.Count; i < AddOrUpdateOrderPaymentCommandHandler.MaxStorefrontPaymentsPerOrder; i++)
            {
                orderAggregate.Order.InPayments.Add(new PaymentIn { Id = $"extra-{i}", Status = nameof(PaymentStatus.New) });
            }

            var act = () => Handle(orderAggregate, new ExpOrderPayment { PaymentGatewayCode = Specified(NewGatewayCode) });

            await act.Should().ThrowAsync<ExecutionError>();
            orderAggregate.Order.InPayments.Should().HaveCount(AddOrUpdateOrderPaymentCommandHandler.MaxStorefrontPaymentsPerOrder);
        }

        [Fact]
        public async Task Handle_Storefront_ChangeMethod_PriceFromMethodAndCurrencyFromOrder()
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var result = await Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(NewGatewayCode) });

            var payment = result.Order.InPayments.Single();
            payment.GatewayCode.Should().Be(NewGatewayCode);
            payment.Price.Should().Be(7m);
            payment.Currency.Should().Be(orderAggregate.Order.Currency);
            payment.Sum.Should().Be(104m);
            _customerOrderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), Times.Once);
        }

        [Fact]
        public async Task Handle_Storefront_SameMethod_KeepsPrice()
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var result = await Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), Comment = Specified("billing address changed") });

            var payment = result.Order.InPayments.Single();
            payment.Price.Should().Be(3m);
            payment.Comment.Should().Be("billing address changed");
        }

        [Fact]
        public async Task Handle_Storefront_ChangeMethod_AmountFollowsRecalculatedTotal()
        {
            // Items 97 + old fee 3 = 100; the new method's fee is 7, so the order total becomes 104.
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var result = await Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(NewGatewayCode) });

            result.Order.Total.Should().Be(104m);
            result.Order.InPayments.Single().Sum.Should().Be(104m);
        }

        [Theory]
        [InlineData(PaymentStatus.Paid, 60, 47)]
        [InlineData(PaymentStatus.Cancelled, 60, 107)]
        [InlineData(PaymentStatus.Voided, 60, 107)]
        public async Task Handle_Storefront_NewPayment_AmountIsWhatIsLeftToPay(PaymentStatus otherPaymentStatus, decimal otherPaymentSum, decimal expectedSum)
        {
            // Items 97 + existing fee 3 + new fee 7 = 107.
            var orderAggregate = GetOrderWithPayment(otherPaymentStatus);
            orderAggregate.Order.InPayments.Single().Sum = otherPaymentSum;

            var result = await Handle(orderAggregate, new ExpOrderPayment { PaymentGatewayCode = Specified(NewGatewayCode) });

            var payment = result.Order.InPayments.Single(x => x.Id != PaymentId);
            payment.Sum.Should().Be(expectedSum);
            payment.Price.Should().Be(7m);
            payment.Currency.Should().Be(orderAggregate.Order.Currency);
        }

        [Fact]
        public async Task Handle_Storefront_OrderThatMustSaveTheCard_CannotSwitchToMethodThatCantSaveIt()
        {
            // E.g. an unpaid order with a subscription switched to cash on the order's payment page.
            _requirement = StoredPaymentRequirement.Required("consent-1", "A subscription will charge this card.");
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);
            orderAggregate.Order.InPayments.Single().GatewayCode = CardGatewayCode;

            var act = () => Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(NewGatewayCode) });

            await act.Should().ThrowAsync<FluentValidation.ValidationException>();
            _customerOrderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), Times.Never);
        }

        [Fact]
        public async Task Handle_Storefront_OrderThatMustSaveTheCard_CanSwitchToCardMethod()
        {
            _requirement = StoredPaymentRequirement.Required("consent-1", "A subscription will charge this card.");
            var orderAggregate = GetOrderWithPayment(PaymentStatus.New);

            var result = await Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), PaymentGatewayCode = Specified(CardGatewayCode) });

            result.Order.InPayments.Single().GatewayCode.Should().Be(CardGatewayCode);
        }

        [Fact]
        public async Task Handle_OrderManager_CanSetAmountOfProcessedPayment()
        {
            var orderAggregate = GetOrderWithPayment(PaymentStatus.Paid);

            var result = await Handle(orderAggregate, new ExpOrderPayment { Id = Specified(PaymentId), Amount = Specified(90m) }, restrictToStorefrontRules: false);

            result.Order.InPayments.Single().Sum.Should().Be(90m);
        }

        private Task<CustomerOrderAggregate> Handle(CustomerOrderAggregate orderAggregate, ExpOrderPayment payment, bool restrictToStorefrontRules = true)
        {
            var request = new AddOrUpdateOrderPaymentCommand
            {
                OrderId = orderAggregate.Order.Id,
                Payment = payment,
                RestrictToStorefrontRules = restrictToStorefrontRules,
            };

            var handler = GetHandler(
                orderAggregate,
                new StubPaymentMethod(OldGatewayCode) { Price = 3m },
                new StubPaymentMethod(NewGatewayCode) { Price = 7m },
                new StubStoredCardPaymentMethod(CardGatewayCode) { Price = 0m });

            return handler.Handle(request, CancellationToken.None);
        }

        private CustomerOrderAggregate GetOrderWithPayment(PaymentStatus status)
        {
            var orderAggregate = GetOrderAggregate();
            orderAggregate.Order.Status = "New";
            orderAggregate.Order.IsCancelled = false;
            orderAggregate.Order.Total = 100m;
            orderAggregate.Order.InPayments =
            [
                new PaymentIn
                {
                    Id = PaymentId,
                    GatewayCode = OldGatewayCode,
                    Status = status.ToString(),
                    Sum = 100m,
                    Price = 3m,
                    Currency = orderAggregate.Order.Currency,
                },
            ];

            return orderAggregate;
        }

        private AddOrUpdateOrderPaymentCommandHandler GetHandler(CustomerOrderAggregate orderAggregate, params PaymentMethod[] paymentMethods)
        {
            var orderAggregateRepositoryMock = new Mock<ICustomerOrderAggregateRepository>();
            orderAggregateRepositoryMock
                .Setup(x => x.GetOrderByIdAsync(orderAggregate.Order.Id))
                .ReturnsAsync(orderAggregate);

            var paymentMethodsSearchServiceMock = new Mock<IPaymentMethodsSearchService>();
            paymentMethodsSearchServiceMock
                .Setup(x => x.SearchAsync(It.Is<PaymentMethodsSearchCriteria>(c => c.IsActive.Value && c.StoreId == orderAggregate.Order.StoreId), It.IsAny<bool>()))
                .ReturnsAsync((PaymentMethodsSearchCriteria criteria, bool _) =>
                {
                    var results = paymentMethods
                        .Where(x => criteria.Codes == null || criteria.Codes.Count == 0 || criteria.Codes.Contains(x.Code))
                        .ToList();

                    return new PaymentMethodsSearchResult { TotalCount = results.Count, Results = results };
                });

            // The order total is 97 for the items plus the fees of the payments.
            var totalsCalculatorMock = new Mock<ICustomerOrderTotalsCalculator>();
            totalsCalculatorMock
                .Setup(x => x.CalculateTotals(It.IsAny<CustomerOrder>()))
                .Callback<CustomerOrder>(order => order.Total = 97m + order.InPayments.Sum(x => x.Price));

            var storedPaymentMethodManagerMock = new Mock<IStoredPaymentMethodManager>();
            storedPaymentMethodManagerMock
                .Setup(x => x.GetRequirementAsync(It.Is<StoredPaymentContext>(c => c.OrderId == orderAggregate.Order.Id)))
                .ReturnsAsync(() => _requirement);
            var orderPaymentMethodsService = new OrderPaymentMethodsService(paymentMethodsSearchServiceMock.Object, storedPaymentMethodManagerMock.Object);

            return new AddOrUpdateOrderPaymentCommandHandler(orderAggregateRepositoryMock.Object, _customerOrderServiceMock.Object, paymentMethodsSearchServiceMock.Object, totalsCalculatorMock.Object, orderPaymentMethodsService);
        }

        private static Optional<T> Specified<T>(T value) => new(value, isSpecified: true);
    }
}
