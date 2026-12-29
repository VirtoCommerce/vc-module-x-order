using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Core.Services;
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
        private readonly IStoredPaymentMethodManager _storedPaymentMethodManager;

        public InitializePaymentCommandHandler(
            ICustomerOrderService customerOrderService,
            IPaymentService paymentService,
            IStoreService storeService,
            IStoredPaymentMethodManager storedPaymentMethodManager)
            : base(customerOrderService, paymentService, storeService)
        {
            _storedPaymentMethodManager = storedPaymentMethodManager;
        }

        [Obsolete("Use the constructor with IStoredPaymentMethodManager: without it, the payment can't ask the provider to save the card.")]
        public InitializePaymentCommandHandler(
            ICustomerOrderService customerOrderService,
            IPaymentService paymentService,
            IStoreService storeService)
            : this(customerOrderService, paymentService, storeService, storedPaymentMethodManager: null)
        {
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

            // A provider that asks to save the card, or to pay with a saved one, when the payment starts (e.g. a hosted page
            // that tokenizes the card) needs the storeForFutureUse, consentId and storedPaymentMethodId already here.
            if (_storedPaymentMethodManager != null)
            {
                var storedPaymentContext = GetStoredPaymentContext(paymentInfo.CustomerOrder, paymentInfo.Payment, request.UserId);
                var prepareResult = await _storedPaymentMethodManager.PrepareAsync(processPaymentRequest, storedPaymentContext);
                if (!prepareResult.IsSuccess)
                {
                    return ErrorResult<InitializePaymentResult>(prepareResult.ErrorMessage);
                }
            }

            var processPaymentResult = await paymentInfo.Payment.PaymentMethod.ProcessPaymentAsync(processPaymentRequest, cancellationToken);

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
        /// The card belongs to the user who pays, who is not always the order's customer. A guest (no user) can neither
        /// save a card nor pay with a saved one.
        /// </summary>
        protected virtual StoredPaymentContext GetStoredPaymentContext(CustomerOrder order, PaymentIn payment, string userId)
        {
            return new StoredPaymentContext
            {
                StoreId = order.StoreId,
                CustomerId = userId,
                OrganizationId = order.OrganizationId,
                PaymentMethodCode = payment.GatewayCode,
                OrderId = order.Id,
                PaymentId = payment.Id,
            };
        }
    }
}
