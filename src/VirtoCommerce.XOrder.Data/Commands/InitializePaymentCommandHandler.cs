using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Validators;

namespace VirtoCommerce.XOrder.Data.Commands
{
    public class InitializePaymentCommandHandler : PaymentCommandHandlerBase, IRequestHandler<InitializePaymentCommand, InitializePaymentResult>
    {
        private readonly ICustomerOrderService _customerOrderService;

        public InitializePaymentCommandHandler(
            ICustomerOrderService customerOrderService,
            IPaymentService paymentService,
            IStoreService storeService)
            : base(customerOrderService, paymentService, storeService)
        {
            _customerOrderService = customerOrderService;
        }

        public async Task<InitializePaymentResult> Handle(InitializePaymentCommand request, CancellationToken cancellationToken)
        {
            var paymentInfo = await GetPaymentInfo(request);

            var validationResult = AbstractTypeFactory<PaymentRequestValidator>.TryCreateInstance().Validate(paymentInfo);
            if (!validationResult.IsValid)
            {
                return ErrorResult<InitializePaymentResult>(validationResult.Errors.FirstOrDefault()?.ErrorMessage);
            }

            var parameters = GetParameters(request);

            var processPaymentRequest = new ProcessPaymentRequest
            {
                OrderId = paymentInfo.CustomerOrder.Id,
                Order = paymentInfo.CustomerOrder,
                PaymentId = paymentInfo.Payment.Id,
                Payment = paymentInfo.Payment,
                StoreId = paymentInfo.Store.Id,
                Store = paymentInfo.Store,
                CultureName = !string.IsNullOrEmpty(request.CultureName)
                    ? request.CultureName
                    : paymentInfo.Store?.DefaultLanguage,
                Parameters = parameters,
            };

            var storedOuterId = paymentInfo.Payment.OuterId;

            var processPaymentResult = await paymentInfo.Payment.PaymentMethod.ProcessPaymentAsync(processPaymentRequest, cancellationToken);

            if (processPaymentResult.IsSuccess && !string.IsNullOrEmpty(processPaymentResult.OuterId) && processPaymentResult.OuterId != storedOuterId)
            {
                await SavePaymentOuterIdAsync(paymentInfo.CustomerOrder.Id, paymentInfo.Payment.Id, processPaymentResult.OuterId);
            }

            var result = new InitializePaymentResult
            {
                StoreId = processPaymentRequest.StoreId,
                PaymentId = processPaymentRequest.PaymentId,
                OrderId = processPaymentRequest.OrderId,
                OrderNumber = paymentInfo.CustomerOrder.Number,
                IsSuccess = processPaymentResult.IsSuccess,
                ErrorMessage = processPaymentResult.ErrorMessage,
                ActionHtmlForm = processPaymentResult.HtmlForm,
                ActionRedirectUrl = processPaymentResult.RedirectUrl,
                PublicParameters = processPaymentResult.PublicParameters,
                PaymentMethodCode = paymentInfo.Payment.PaymentMethod.Code,
                PaymentActionType = paymentInfo.Payment.PaymentMethod.PaymentMethodType.ToString()
            };

            return result;
        }

        /// <summary>
        /// Stores the payment's external id that the payment method returned when it initialized the payment,
        /// so that later payment steps can be matched to it. Other changes of the payment are not saved here.
        /// </summary>
        protected virtual async Task SavePaymentOuterIdAsync(string orderId, string paymentId, string outerId)
        {
            var order = await _customerOrderService.GetByIdAsync(orderId, CustomerOrderResponseGroup.Full.ToString());
            var payment = order?.InPayments?.FirstOrDefault(x => x.Id == paymentId);

            if (payment != null)
            {
                payment.OuterId = outerId;
                await _customerOrderService.SaveChangesAsync([order]);
            }
        }
    }
}
