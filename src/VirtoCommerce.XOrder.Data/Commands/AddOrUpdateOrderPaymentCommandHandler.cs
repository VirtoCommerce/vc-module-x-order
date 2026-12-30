using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using MediatR;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.Search;
using VirtoCommerce.PaymentModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Services;
using OrderStatus = VirtoCommerce.OrdersModule.Core.ModuleConstants.CustomerOrderStatus;

namespace VirtoCommerce.XOrder.Data.Commands
{
    public class AddOrUpdateOrderPaymentCommandHandler : IRequestHandler<AddOrUpdateOrderPaymentCommand, CustomerOrderAggregate>
    {
        /// <summary>
        /// The most payments an order can have when a payment is added under the storefront rules.
        /// </summary>
        public const int MaxStorefrontPaymentsPerOrder = 10;

        /// <summary>
        /// Payment statuses a storefront caller may change.
        /// </summary>
        protected static readonly IReadOnlyList<PaymentStatus> StorefrontEditablePaymentStatuses = Array.AsReadOnly([PaymentStatus.New, PaymentStatus.Custom]);

        /// <summary>
        /// Order statuses in which a storefront caller may not add or change payments.
        /// </summary>
        protected static readonly IReadOnlyList<string> ClosedOrderStatuses = Array.AsReadOnly([OrderStatus.Cancelled, OrderStatus.Completed]);

        /// <summary>
        /// Payment statuses that no longer cover any part of the order.
        /// </summary>
        protected static readonly IReadOnlyList<PaymentStatus> InactivePaymentStatuses = Array.AsReadOnly([PaymentStatus.Cancelled, PaymentStatus.Voided, PaymentStatus.Refunded, PaymentStatus.Declined, PaymentStatus.Error]);

        private readonly ICustomerOrderAggregateRepository _customerOrderAggregateRepository;
        private readonly ICustomerOrderService _customerOrderService;
        private readonly IPaymentMethodsSearchService _paymentMethodsSearchService;
        private readonly ICustomerOrderTotalsCalculator _totalsCalculator;
        private readonly IOrderPaymentMethodsService _orderPaymentMethodsService;

        public AddOrUpdateOrderPaymentCommandHandler(
            ICustomerOrderAggregateRepository customerOrderAggregateRepository,
            ICustomerOrderService customerOrderService,
            IPaymentMethodsSearchService paymentMethodsSearchService,
            ICustomerOrderTotalsCalculator totalsCalculator,
            IOrderPaymentMethodsService orderPaymentMethodsService)
        {
            _customerOrderAggregateRepository = customerOrderAggregateRepository;
            _customerOrderService = customerOrderService;
            _paymentMethodsSearchService = paymentMethodsSearchService;
            _totalsCalculator = totalsCalculator;
            _orderPaymentMethodsService = orderPaymentMethodsService;
        }

        [Obsolete("Use the constructor with IOrderPaymentMethodsService. Without it, an order that must save the card (e.g. one with a subscription) can be switched to a payment method that can't save one.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public AddOrUpdateOrderPaymentCommandHandler(
            ICustomerOrderAggregateRepository customerOrderAggregateRepository,
            ICustomerOrderService customerOrderService,
            IPaymentMethodsSearchService paymentMethodsSearchService,
            ICustomerOrderTotalsCalculator totalsCalculator)
            : this(customerOrderAggregateRepository, customerOrderService, paymentMethodsSearchService, totalsCalculator, orderPaymentMethodsService: null)
        {
        }

        [Obsolete("Use the constructor with ICustomerOrderTotalsCalculator. Without it, a storefront payment amount is taken from the order total before the new payment fee is added.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public AddOrUpdateOrderPaymentCommandHandler(
            ICustomerOrderAggregateRepository customerOrderAggregateRepository,
            ICustomerOrderService customerOrderService,
            IPaymentMethodsSearchService paymentMethodsSearchService)
            : this(customerOrderAggregateRepository, customerOrderService, paymentMethodsSearchService, totalsCalculator: null, orderPaymentMethodsService: null)
        {
        }

        public virtual async Task<CustomerOrderAggregate> Handle(AddOrUpdateOrderPaymentCommand request, CancellationToken cancellationToken)
        {
            var orderAggregate = await _customerOrderAggregateRepository.GetOrderByIdAsync(request.OrderId)
                ?? throw ValidationError($"Order does not exist, ID: '{request.OrderId}'");

            var paymentId = request.Payment.Id?.Value;
            var payment = orderAggregate.Order.InPayments.FirstOrDefault(s => paymentId != null && s.Id == paymentId);
            var previousGatewayCode = payment?.GatewayCode;

            if (request.RestrictToStorefrontRules)
            {
                ValidateStorefrontRequest(orderAggregate.Order, payment, request.Payment);
            }

            var isNewPayment = payment == null;
            payment = request.Payment.MapTo(payment);

            var availablePaymentMethods = await GetAvailablePaymentMethodsAsync(orderAggregate.Order, payment.GatewayCode);

            if (request.RestrictToStorefrontRules)
            {
                SetServerOwnedValues(orderAggregate.Order, payment, isNewPayment, previousGatewayCode, availablePaymentMethods);
            }

            await orderAggregate.AddPaymentAsync(payment, availablePaymentMethods);

            if (request.RestrictToStorefrontRules && IsRepriced(isNewPayment, previousGatewayCode, payment))
            {
                SetPaymentAmount(orderAggregate.Order, payment);
            }

            if (!request.Payment.DynamicProperties.IsNullOrEmpty())
            {
                await orderAggregate.UpdatePaymentDynamicProperties(paymentId, request.Payment.DynamicProperties);
            }

            await _customerOrderService.SaveChangesAsync(new[] { orderAggregate.Order });

            return orderAggregate;
        }

        /// <summary>
        /// Storefront rules for the request: no server-owned fields in the input, an open order,
        /// an existing payment that is still New or Custom, and a limited number of payments per order.
        /// </summary>
        protected virtual void ValidateStorefrontRequest(CustomerOrder order, PaymentIn existingPayment, ExpOrderPayment input)
        {
            if (HasServerOwnedValues(input))
            {
                throw ValidationError("The payment amount, price, currency and outer ID are set by the server and cannot be changed.");
            }

            if (IsOrderClosed(order))
            {
                throw ValidationError($"Payments of an order in the '{order.Status}' status cannot be changed.");
            }

            if (existingPayment != null)
            {
                ValidateStorefrontPaymentUpdate(existingPayment);
            }
            else
            {
                ValidateStorefrontPaymentAddition(order, input);
            }
        }

        /// <summary>
        /// Only New or Custom payments can be changed under the storefront rules.
        /// </summary>
        protected virtual void ValidateStorefrontPaymentUpdate(PaymentIn existingPayment)
        {
            var paymentStatus = GetPaymentStatus(existingPayment);
            if (!StorefrontEditablePaymentStatuses.Contains(paymentStatus))
            {
                throw ValidationError($"A payment in the '{paymentStatus}' status cannot be changed.");
            }
        }

        /// <summary>
        /// A new payment cannot reuse an id that is not in the order and cannot exceed <see cref="MaxStorefrontPaymentsPerOrder"/>.
        /// </summary>
        protected virtual void ValidateStorefrontPaymentAddition(CustomerOrder order, ExpOrderPayment input)
        {
            if (!string.IsNullOrEmpty(input.Id?.Value))
            {
                throw ValidationError($"Payment does not exist, ID: '{input.Id.Value}'");
            }

            if (order.InPayments.Count >= MaxStorefrontPaymentsPerOrder)
            {
                throw ValidationError($"An order cannot have more than {MaxStorefrontPaymentsPerOrder} payments.");
            }
        }

        /// <summary>
        /// Sets the values a storefront caller cannot choose: the order currency, the fee of the selected payment method
        /// and, for a new payment, the order total as the amount.
        /// </summary>
        protected virtual void SetServerOwnedValues(CustomerOrder order, PaymentIn payment, bool isNewPayment, string previousGatewayCode, IEnumerable<PaymentMethod> availablePaymentMethods)
        {
            payment.Currency = order.Currency;

            if (IsRepriced(isNewPayment, previousGatewayCode, payment))
            {
                var paymentMethod = availablePaymentMethods?.FirstOrDefault(x => x.Code.EqualsIgnoreCase(payment.GatewayCode));
                payment.Price = paymentMethod?.Price ?? 0m;
                payment.DiscountAmount = paymentMethod?.DiscountAmount ?? 0m;
            }
        }

        /// <summary>
        /// Sets the amount of a new or re-priced storefront payment to what is left to pay: the order total, recalculated
        /// with the payment fee, minus the amounts of the order's other active payments.
        /// </summary>
        protected virtual void SetPaymentAmount(CustomerOrder order, PaymentIn payment)
        {
            _totalsCalculator?.CalculateTotals(order);

            var otherPaymentsSum = order.InPayments
                .Where(x => !ReferenceEquals(x, payment) && IsActivePayment(x))
                .Sum(x => x.Sum);

            payment.Sum = Math.Max(0m, order.Total - otherPaymentsSum);
        }

        /// <summary>
        /// False for payments that no longer cover any part of the order: cancelled, voided, refunded, declined or failed.
        /// </summary>
        protected virtual bool IsActivePayment(PaymentIn payment)
        {
            return !payment.IsCancelled && !InactivePaymentStatuses.Contains(GetPaymentStatus(payment));
        }

        /// <summary>
        /// Active payment methods of the order's store; only the method with <paramref name="gatewayCode"/> when it is set.
        /// With <see cref="IOrderPaymentMethodsService"/>, the methods the order can be paid with: a payment can't be switched
        /// to a method the storefront doesn't offer for the order (e.g. cash for an order with a subscription).
        /// </summary>
        protected virtual async Task<IList<PaymentMethod>> GetAvailablePaymentMethodsAsync(CustomerOrder order, string gatewayCode)
        {
            if (_orderPaymentMethodsService != null)
            {
                var methods = await _orderPaymentMethodsService.GetAvailablePaymentMethodsAsync(order);
                return string.IsNullOrEmpty(gatewayCode)
                    ? methods
                    : methods.Where(x => x.Code.EqualsIgnoreCase(gatewayCode)).ToList();
            }

            var criteria = new PaymentMethodsSearchCriteria
            {
                IsActive = true,
                StoreId = order.StoreId,
            };

            if (!string.IsNullOrEmpty(gatewayCode))
            {
                criteria.Codes = new List<string> { gatewayCode };
            }

            var result = await _paymentMethodsSearchService.SearchAsync(criteria);

            return result.Results;
        }

        private static bool IsRepriced(bool isNewPayment, string previousGatewayCode, PaymentIn payment)
        {
            return isNewPayment || IsGatewayChanged(previousGatewayCode, payment);
        }

        private static bool IsGatewayChanged(string previousGatewayCode, PaymentIn payment)
        {
            return !string.Equals(previousGatewayCode, payment.GatewayCode, StringComparison.OrdinalIgnoreCase);
        }

        protected virtual bool IsOrderClosed(CustomerOrder order)
        {
            return order.IsCancelled || ClosedOrderStatuses.Contains(order.Status, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>
        /// The payment status as the order is stored: the Status text (custom texts count as Custom), or PaymentStatus when the text is empty.
        /// </summary>
        protected virtual PaymentStatus GetPaymentStatus(PaymentIn payment)
        {
            return string.IsNullOrEmpty(payment.Status)
                ? payment.PaymentStatus
                : EnumUtility.SafeParse(payment.Status, PaymentStatus.Custom);
        }

        private static bool HasServerOwnedValues(ExpOrderPayment input)
        {
            return IsSpecified(input.Amount) || IsSpecified(input.Price) || IsSpecified(input.Currency) || IsSpecified(input.OuterId);
        }

        private static bool IsSpecified<T>(Optional<T> value)
        {
            return value?.IsSpecified == true;
        }

        private static ExecutionError ValidationError(string message)
        {
            return new ExecutionError(message) { Code = Constants.ValidationErrorCode };
        }
    }
}
