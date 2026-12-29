using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Core.Services;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Data.Commands;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Handlers
{
    public class InitializePaymentCommandHandlerTests
    {
        private readonly RecordingPaymentMethod _paymentMethod = new() { IsActive = true };
        private readonly Mock<IStoredPaymentMethodManager> _manager = new();
        private readonly Mock<ICustomerOrderService> _orderService = new();
        private readonly CustomerOrder _order;

        public InitializePaymentCommandHandlerTests()
        {
            var payment = new PaymentIn { Id = "payment-1", GatewayCode = RecordingPaymentMethod.MethodCode, PaymentMethod = _paymentMethod, PaymentStatus = PaymentStatus.Pending };
            _order = new CustomerOrder { Id = "order-1", Number = "CO-1", StoreId = "store-1", CustomerId = "customer-1", OrganizationId = "organization-1", InPayments = [payment] };

            _orderService
                .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
                .ReturnsAsync(() => [_order]);
            _manager
                .Setup(x => x.PrepareAsync(It.IsAny<ProcessPaymentRequest>(), It.IsAny<StoredPaymentContext>()))
                .ReturnsAsync(StoredPaymentMethodOperationResult.Success());
        }

        private InitializePaymentCommandHandler Handler
        {
            get
            {
                var storeService = new Mock<IStoreService>();
                storeService
                    .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
                    .ReturnsAsync([new Store { Id = "store-1" }]);

                return new InitializePaymentCommandHandler(_orderService.Object, new Mock<IPaymentService>().Object, storeService.Object, _manager.Object);
            }
        }

        private static InitializePaymentCommand PaidBy(string userId, params (string Key, string Value)[] parameters)
        {
            return new InitializePaymentCommand
            {
                OrderId = "order-1",
                PaymentId = "payment-1",
                UserId = userId,
                Parameters = parameters.Select(x => new KeyValue { Key = x.Key, Value = x.Value }).ToArray(),
            };
        }

        [Fact]
        public async Task Handle_TheProviderLearnsAtTheStartThatTheCardIsToBeSaved()
        {
            StoredPaymentContext context = null;
            _manager
                .Setup(x => x.PrepareAsync(It.IsAny<ProcessPaymentRequest>(), It.IsAny<StoredPaymentContext>()))
                .Callback<ProcessPaymentRequest, StoredPaymentContext>((request, ctx) =>
                {
                    context = ctx;
                    request.StoreForFutureUse = true;
                    request.ConsentId = "consent-1";
                })
                .ReturnsAsync(StoredPaymentMethodOperationResult.Success());

            var result = await Handler.Handle(PaidBy("colleague-1", (StoredCredentialParameterNames.StoreForFutureUse, "true")), CancellationToken.None);

            result.IsSuccess.Should().BeTrue();
            context.CustomerId.Should().Be("colleague-1", "the card is saved for the user who pays");
            context.PaymentMethodCode.Should().Be(RecordingPaymentMethod.MethodCode);
            context.OrderId.Should().Be("order-1");
            var request = _paymentMethod.Requests.Should().ContainSingle().Subject;
            request.StoreForFutureUse.Should().BeTrue();
            request.ConsentId.Should().Be("consent-1");
        }

        [Fact]
        public async Task Handle_RefusedPreparation_StartsNoPayment()
        {
            _manager
                .Setup(x => x.PrepareAsync(It.IsAny<ProcessPaymentRequest>(), It.IsAny<StoredPaymentContext>()))
                .ReturnsAsync(StoredPaymentMethodOperationResult.Fail("This saved card can't be used. Choose another card."));

            var result = await Handler.Handle(PaidBy("customer-1", (StoredCredentialParameterNames.StoredPaymentMethodId, "card-of-someone-else")), CancellationToken.None);

            result.IsSuccess.Should().BeFalse();
            result.ErrorMessage.Should().Be("This saved card can't be used. Choose another card.");
            _paymentMethod.Requests.Should().BeEmpty();
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Handle_MethodThatCantSaveTheCard_StartsOnlyWhenTheOrderNeedsNoSavedCard(bool isRequired)
        {
            _manager
                .Setup(x => x.GetRequirementAsync(It.IsAny<StoredPaymentContext>()))
                .ReturnsAsync(new StoredPaymentRequirement { IsRequired = isRequired });

            var result = await Handler.Handle(PaidBy("customer-1"), CancellationToken.None);

            result.IsSuccess.Should().Be(!isRequired);
            _paymentMethod.Requests.Should().HaveCount(isRequired ? 0 : 1, "the customer must not pay at the provider first and be refused afterwards");
            if (isRequired)
            {
                result.ErrorMessage.Should().Be("This order can only be paid with a card that can be saved. Choose a card payment method.");
            }
        }

        [Theory]
        [InlineData(PaymentStatus.Authorized, false)]
        [InlineData(PaymentStatus.Voided, false)]
        [InlineData(PaymentStatus.New, true)]
        [InlineData(PaymentStatus.Declined, true)]
        public async Task Handle_StartsOnlyAnUnfinishedPayment(PaymentStatus status, bool isStarted)
        {
            _order.InPayments.Single().PaymentStatus = status;

            var result = await Handler.Handle(PaidBy("customer-1"), CancellationToken.None);

            result.IsSuccess.Should().Be(isStarted);
            _paymentMethod.Requests.Should().HaveCount(isStarted ? 1 : 0);
        }

        private sealed class RecordingPaymentMethod : PaymentMethod
        {
            public const string MethodCode = "RecordingPaymentMethod";

            public RecordingPaymentMethod() : base(MethodCode)
            {
            }

            public override PaymentMethodType PaymentMethodType => PaymentMethodType.Standard;
            public override PaymentMethodGroupType PaymentMethodGroupType => PaymentMethodGroupType.BankCard;

            public List<ProcessPaymentRequest> Requests { get; } = [];

            public override Task<ProcessPaymentRequestResult> ProcessPaymentAsync(ProcessPaymentRequest request, CancellationToken cancellationToken = default)
            {
                Requests.Add(request);
                return Task.FromResult(new ProcessPaymentRequestResult { IsSuccess = true, NewPaymentStatus = PaymentStatus.Pending });
            }
        }
    }
}
