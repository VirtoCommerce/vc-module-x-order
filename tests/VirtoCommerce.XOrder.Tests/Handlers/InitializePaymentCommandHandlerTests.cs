using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Data.Commands;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Handlers
{
    public class InitializePaymentCommandHandlerTests
    {
        private const string OrderId = "order-1";
        private const string PaymentId = "payment-1";
        private const string StoreId = "store-1";
        private const string TransactionId = "transaction-1";

        private readonly Mock<ICustomerOrderService> _customerOrderServiceMock = new();
        private readonly Mock<IPaymentService> _paymentServiceMock = new();
        private readonly Mock<IStoreService> _storeServiceMock = new();
        private readonly List<CustomerOrder> _savedOrders = [];

        public InitializePaymentCommandHandlerTests()
        {
            _storeServiceMock
                .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
                .ReturnsAsync([new Store { Id = StoreId }]);

            _customerOrderServiceMock
                .Setup(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()))
                .Callback<IList<CustomerOrder>>(_savedOrders.AddRange)
                .Returns(Task.CompletedTask);
        }

        [Fact]
        public async Task Handle_InitializationReturnsOuterId_StoresItWithThePayment()
        {
            // Arrange
            SetupOrder(storedOuterId: null, new OuterIdPaymentMethod(new ProcessPaymentRequestResult { IsSuccess = true, OuterId = TransactionId }));

            // Act
            var result = await CreateHandler().Handle(CreateCommand(), CancellationToken.None);

            // Assert
            result.IsSuccess.Should().BeTrue();
            _savedOrders.Should().ContainSingle()
                .Which.InPayments.Should().ContainSingle(x => x.Id == PaymentId)
                .Which.OuterId.Should().Be(TransactionId);
        }

        [Fact]
        public async Task Handle_StoresOnlyTheOuterId()
        {
            // Arrange: other changes a payment method makes to the payment during initialization are not saved
            var method = new OuterIdPaymentMethod(new ProcessPaymentRequestResult { IsSuccess = true, OuterId = TransactionId })
            {
                OnProcess = payment =>
                {
                    payment.PaymentStatus = PaymentStatus.Voided;
                    payment.Comment = "changed";
                },
            };
            SetupOrder(storedOuterId: null, method);

            // Act
            await CreateHandler().Handle(CreateCommand(), CancellationToken.None);

            // Assert
            var payment = _savedOrders.Should().ContainSingle().Which.InPayments.Single();
            payment.OuterId.Should().Be(TransactionId);
            payment.PaymentStatus.Should().Be(PaymentStatus.New);
            payment.Comment.Should().BeNull();
        }

        [Theory]
        [InlineData(false, TransactionId, null)]
        [InlineData(true, null, null)]
        [InlineData(true, "", null)]
        [InlineData(true, TransactionId, TransactionId)]
        public async Task Handle_NothingNewToStore_OrderIsNotSaved(bool isSuccess, string outerId, string storedOuterId)
        {
            // Arrange
            SetupOrder(storedOuterId, new OuterIdPaymentMethod(new ProcessPaymentRequestResult { IsSuccess = isSuccess, OuterId = outerId }));

            // Act
            await CreateHandler().Handle(CreateCommand(), CancellationToken.None);

            // Assert
            _customerOrderServiceMock.Verify(x => x.SaveChangesAsync(It.IsAny<IList<CustomerOrder>>()), Times.Never);
        }

        private InitializePaymentCommandHandler CreateHandler()
        {
            return new InitializePaymentCommandHandler(_customerOrderServiceMock.Object, _paymentServiceMock.Object, _storeServiceMock.Object);
        }

        private static InitializePaymentCommand CreateCommand()
        {
            return new InitializePaymentCommand { OrderId = OrderId, PaymentId = PaymentId };
        }

        // every load returns a new copy of the stored order, as the order service does
        private void SetupOrder(string storedOuterId, PaymentMethod paymentMethod)
        {
            paymentMethod.IsActive = true;

            _customerOrderServiceMock
                .Setup(x => x.GetAsync(It.Is<IList<string>>(ids => ids.Contains(OrderId)), It.IsAny<string>(), It.IsAny<bool>()))
                .ReturnsAsync(() =>
                [
                    new CustomerOrder
                    {
                        Id = OrderId,
                        StoreId = StoreId,
                        InPayments =
                        [
                            new PaymentIn
                            {
                                Id = PaymentId,
                                OrderId = OrderId,
                                OuterId = storedOuterId,
                                PaymentStatus = PaymentStatus.New,
                                PaymentMethod = paymentMethod,
                            },
                        ],
                    },
                ]);
        }

        private sealed class OuterIdPaymentMethod(ProcessPaymentRequestResult result) : PaymentMethod("OuterIdMethod")
        {
            public System.Action<PaymentIn> OnProcess { get; init; }

            public override PaymentMethodType PaymentMethodType => PaymentMethodType.Standard;

            public override PaymentMethodGroupType PaymentMethodGroupType => PaymentMethodGroupType.BankCard;

            public override Task<ProcessPaymentRequestResult> ProcessPaymentAsync(ProcessPaymentRequest request, CancellationToken cancellationToken = default)
            {
                var payment = (PaymentIn)request.Payment;
                payment.OuterId = result.OuterId;
                OnProcess?.Invoke(payment);

                return Task.FromResult(result);
            }
        }
    }
}
