using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.Extensions.Logging;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model;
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
    public class AuthorizePaymentCommandHandler : PaymentCommandHandlerBase, IRequestHandler<AuthorizePaymentCommand, AuthorizePaymentResult>
    {
        private readonly ICustomerOrderService _customerOrderService;
        private readonly IStoredPaymentMethodManager _storedPaymentMethodManager;
        private readonly ILogger<AuthorizePaymentCommandHandler> _logger;

        public AuthorizePaymentCommandHandler(
            ICustomerOrderService customerOrderService,
            IPaymentService paymentService,
            IStoreService storeService,
            IStoredPaymentMethodManager storedPaymentMethodManager,
            ILogger<AuthorizePaymentCommandHandler> logger)
            : base(customerOrderService, paymentService, storeService)
        {
            _customerOrderService = customerOrderService;
            _storedPaymentMethodManager = storedPaymentMethodManager;
            _logger = logger;
        }

        [Obsolete("Use the constructor with IStoredPaymentMethodManager: without it, the payment can neither save the card nor use a saved one.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public AuthorizePaymentCommandHandler(
            ICustomerOrderService customerOrderService,
            IPaymentService paymentService,
            IStoreService storeService)
            : this(customerOrderService, paymentService, storeService, storedPaymentMethodManager: null, logger: null)
        {
        }

        public async Task<AuthorizePaymentResult> Handle(AuthorizePaymentCommand request, CancellationToken cancellationToken)
        {
            var paymentInfo = await GetPaymentInfo(request);

            var validationResult = AbstractTypeFactory<PaymentRequestValidator>.TryCreateInstance().Validate(paymentInfo);
            if (!validationResult.IsValid)
            {
                return ErrorResult<AuthorizePaymentResult>(validationResult.Errors.FirstOrDefault()?.ErrorMessage);
            }

            var parameters = GetParameters(request);

            var validatePostProcessResult = await paymentInfo.Payment.PaymentMethod.ValidatePostProcessRequestAsync(parameters, cancellationToken);
            if (!validatePostProcessResult.IsSuccess)
            {
                return ErrorResult<AuthorizePaymentResult>(validatePostProcessResult.ErrorMessage);
            }

            var postProcessPaymentRequest = new PostProcessPaymentRequest
            {
                OrderId = paymentInfo.CustomerOrder.Id,
                Order = paymentInfo.CustomerOrder,
                PaymentId = paymentInfo.Payment.Id,
                Payment = paymentInfo.Payment,
                StoreId = paymentInfo.CustomerOrder.StoreId,
                Store = paymentInfo.Store,
                CultureName = !string.IsNullOrEmpty(request.CultureName)
                    ? request.CultureName
                    : paymentInfo.Store?.DefaultLanguage,
                Parameters = parameters,
            };

            // Save the card or pay with a saved one: the posted storeForFutureUse, consentId and storedPaymentMethodId
            // become typed request fields, and a saved card is checked against the user who pays.
            var storedPaymentContext = GetStoredPaymentContext(paymentInfo.CustomerOrder, paymentInfo.Payment, request.UserId);
            var prepareResult = await PrepareStoredPaymentMethodAsync(paymentInfo.Payment, postProcessPaymentRequest, storedPaymentContext);
            if (!prepareResult.IsSuccess)
            {
                return ErrorResult<AuthorizePaymentResult>(prepareResult.ErrorMessage);
            }

            var processPaymentRequestResult = await paymentInfo.Payment.PaymentMethod.PostProcessPaymentAsync(postProcessPaymentRequest, cancellationToken);

            if (processPaymentRequestResult.IsSuccess)
            {
                paymentInfo.Payment.Status = processPaymentRequestResult.NewPaymentStatus.ToString();

                await _customerOrderService.SaveChangesAsync(new[] { paymentInfo.CustomerOrder });

                await SaveStoredPaymentMethodAsync(postProcessPaymentRequest, processPaymentRequestResult, storedPaymentContext);
            }

            return ToResult(processPaymentRequestResult);
        }

        private async Task<StoredPaymentMethodOperationResult> PrepareStoredPaymentMethodAsync(PaymentIn payment, PostProcessPaymentRequest request, StoredPaymentContext context)
        {
            // The obsolete constructor has no manager: the payment works as before saved cards.
            if (_storedPaymentMethodManager == null)
            {
                return StoredPaymentMethodOperationResult.Success();
            }

            var result = await _storedPaymentMethodManager.PrepareAsync(request, context);
            if (result.IsSuccess && !await CanPayAsRequiredAsync(payment, request, context))
            {
                return StoredPaymentMethodOperationResult.Fail("This order can only be paid with a card that can be saved. Choose a card payment method.");
            }

            return result;
        }

        /// <summary>
        /// The payment's outcome for the storefront. Where to confirm the payment with the bank, and the provider's
        /// parameters for that, go out only when the bank asks for it.
        /// </summary>
        protected virtual AuthorizePaymentResult ToResult(PostProcessPaymentRequestResult paymentResult)
        {
            var result = new AuthorizePaymentResult
            {
                IsSuccess = paymentResult.IsSuccess,
                ErrorMessage = paymentResult.ErrorMessage,
            };

            if (paymentResult.Outcome == ChargeOutcome.RequiresAction)
            {
                result.RequiresAction = true;
                result.ActionRedirectUrl = paymentResult.RecoveryUrl;
                result.PublicParameters = paymentResult.PublicParameters ?? [];
            }

            return result;
        }

        /// <summary>
        /// The card belongs to the user who pays, who is not always the order's customer: a colleague may pay an order of
        /// the same organization. A guest (no user) can neither save a card nor pay with a saved one.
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

        /// <summary>
        /// An order that must leave a saved card behind (e.g. one with a subscription) can't be paid with a method that
        /// can't save one, even when the payment was switched to it before the rule applied.
        /// </summary>
        protected virtual async Task<bool> CanPayAsRequiredAsync(PaymentIn payment, PostProcessPaymentRequest request, StoredPaymentContext context)
        {
            if (payment.PaymentMethod is ISupportStoredCredentialFlow || request.StoredPaymentMethod != null)
            {
                return true;
            }

            var requirement = await _storedPaymentMethodManager.GetRequirementAsync(context);
            return requirement?.IsRequired != true;
        }

        /// <summary>
        /// Records the card the payment method saved, or marks the saved card that paid as used.
        /// The payment is already approved and saved, so a failure here is logged instead of failing it.
        /// </summary>
        protected virtual async Task SaveStoredPaymentMethodAsync(PostProcessPaymentRequest request, PostProcessPaymentRequestResult result, StoredPaymentContext context)
        {
            if (_storedPaymentMethodManager == null)
            {
                return;
            }

            try
            {
                await _storedPaymentMethodManager.SaveFromPaymentAsync(request, result, context);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Saving the card of payment {PaymentId} of order {OrderId} failed", context.PaymentId, context.OrderId);
            }
        }
    }
}
