using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.MarketingModule.Core.Model.Promotions.Search;
using VirtoCommerce.MarketingModule.Core.Search;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Model.Requests;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.Domain;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Validators;

namespace VirtoCommerce.XOrder.Core
{
    public class CustomerOrderAggregate : Entity, IAggregateRoot, ICloneable
    {
        private readonly IDynamicPropertyUpdaterService _dynamicPropertyUpdaterService;
        private readonly IPromotionUsageSearchService _promotionUsageSearchService;

        public CustomerOrderAggregate(IDynamicPropertyUpdaterService dynamicPropertyUpdaterService,
            IPromotionUsageSearchService promotionUsageSearchService)
        {
            _dynamicPropertyUpdaterService = dynamicPropertyUpdaterService;
            _promotionUsageSearchService = promotionUsageSearchService;
        }

        public CustomerOrder Order { get; protected set; }

        public Currency Currency { get; protected set; }

        public IList<Currency> AllCurrencies { get; protected set; }

        public Store Store { get; protected set; }

        /// <summary>
        /// Ids of the line items whose product name or SKU contain every word of the order search keyword.
        /// Empty without a keyword, and when no single line holds every word (the order was found by other fields).
        /// </summary>
        public IList<string> MatchedLineItemIds { get; set; } = [];

        public IList<OrderTotalAggregate> OrderTotals
        {
            get
            {
                var orderTotals = Order.OrderTotals?.Select(x => new OrderTotalAggregate() { OrderTotal = x }).ToList() ?? [];

                foreach (var item in orderTotals)
                {
                    item.IsDefaultTotalCurrency = Order.Currency.EqualsIgnoreCase(item.OrderTotal.CurrencyCode);
                    item.Currency = AllCurrencies?.FirstOrDefault(x => x.Code.EqualsIgnoreCase(item.OrderTotal.CurrencyCode)) ?? Currency;
                }

                return orderTotals;
            }
        }

        public CustomerOrderAggregate GrabCustomerOrder(CustomerOrder order, Currency mainCurrency, IList<Currency> currencyList, Store store)
        {
            Order = order;
            Currency = mainCurrency;
            AllCurrencies = currencyList;
            Store = store;

            return this;
        }

        public void ChangeOrderStatus(string status)
        {
            Order.Status = status;
        }

        public Task<ProcessPaymentRequestResult> ProcessOrderPayment(ProcessPaymentRequest request)
        {
            return ProcessOrderPayment(request, default);
        }

        public async Task<ProcessPaymentRequestResult> ProcessOrderPayment(ProcessPaymentRequest request, CancellationToken cancellationToken)
        {
            var result = new ProcessPaymentRequestResult();

            //Do not allow to mutate order internal state in a payment gateway code
            request.Order = Order.Clone() as CustomerOrder;
            var inPayment = Order.InPayments.FirstOrDefault(x => x.Id == request.PaymentId);
            if (inPayment != null)
            {
                // Do not allow to mutate payment internal state in a payment gateway code
                request.Payment = inPayment.Clone() as PaymentIn;
            }

            var validationResult = AbstractTypeFactory<ProcessPaymentRequestValidator>.TryCreateInstance().Validate(request);
            if (!validationResult.IsValid)
            {
                return new ProcessPaymentRequestResult
                {
                    IsSuccess = false,
                    ErrorMessage = string.Join(' ', validationResult.Errors)
                };
            }

            if (inPayment != null)
            {
                //This is definitely bad that we execute external business logic here, it must be done via domain events or in the event handler
                //inside this aggregate we should do only related to order entities changes and should avoid of execution of external logic
                result = await inPayment.PaymentMethod.ProcessPaymentAsync(request, cancellationToken);
                if (result.OuterId != null)
                {
                    inPayment.OuterId = result.OuterId;
                }
                //Update internal state with data from results
                inPayment.Status = result.NewPaymentStatus.ToString();
                inPayment.Transactions = ((PaymentIn)request.Payment).Transactions;
            }

            return result;
        }

        public virtual async Task<CustomerOrderAggregate> UpdateOrderDynamicProperties(IList<DynamicPropertyValue> dynamicProperties)
        {
            await _dynamicPropertyUpdaterService.UpdateDynamicPropertyValues(Order, dynamicProperties);

            return this;
        }

        public virtual async Task<CustomerOrderAggregate> UpdateItemDynamicProperties(string lineItemId, IList<DynamicPropertyValue> dynamicProperties)
        {
            var lineItem = Order.Items.FirstOrDefault(x => x.Id == lineItemId);
            if (lineItem != null)
            {
                await _dynamicPropertyUpdaterService.UpdateDynamicPropertyValues(lineItem, dynamicProperties);
            }

            return this;
        }

        public virtual async Task<CustomerOrderAggregate> UpdateShipmentDynamicProperties(string shipmentId, IList<DynamicPropertyValue> dynamicProperties)
        {
            var shipment = Order.Shipments.FirstOrDefault(x => x.Id == shipmentId);
            if (shipment != null)
            {
                await _dynamicPropertyUpdaterService.UpdateDynamicPropertyValues(shipment, dynamicProperties);
            }

            return this;
        }

        public virtual async Task<CustomerOrderAggregate> UpdatePaymentDynamicProperties(string paymentId, IList<DynamicPropertyValue> dynamicProperties)
        {
            var payment = Order.InPayments.FirstOrDefault(x => x.Id == paymentId);
            if (payment != null)
            {
                await _dynamicPropertyUpdaterService.UpdateDynamicPropertyValues(payment, dynamicProperties);
            }

            return this;
        }

        public virtual async Task<CustomerOrderAggregate> AddPaymentAsync([DisallowNull] PaymentIn payment, IEnumerable<PaymentMethod> availPaymentMethods)
        {
            var validationContext = new OrderPaymentValidationContext
            {
                Payment = payment,
                AvailPaymentMethods = availPaymentMethods
            };

            AbstractTypeFactory<OrderPaymentValidator>.TryCreateInstance().ValidateAndThrow(validationContext);

            payment.Currency ??= Order.Currency;
            payment.CustomerId ??= Order.CustomerId;

            if (payment.BillingAddress != null)
            {
                payment.BillingAddress.Key = null;
            }

            await RemoveExistingPaymentAsync(payment);

            Order.InPayments.Add(payment);

            return this;
        }

        protected virtual Task<CustomerOrderAggregate> RemoveExistingPaymentAsync([DisallowNull] PaymentIn payment)
        {
            var existingPayment = !payment.IsTransient() ? Order.InPayments.FirstOrDefault(s => s.Id == payment.Id) : null;
            if (existingPayment != null)
            {
                Order.InPayments.Remove(existingPayment);
            }

            return Task.FromResult(this);
        }

        public virtual async Task<IEnumerable<string>> GetCustomerOrderCoupons()
        {
            var criteria = AbstractTypeFactory<PromotionUsageSearchCriteria>.TryCreateInstance();
            criteria.ObjectId = Order.Id;
            criteria.ObjectType = nameof(CustomerOrder);

            var promotionUsages = await _promotionUsageSearchService.SearchAllNoCloneAsync(criteria);

            return promotionUsages.Select(x => x.CouponCode);
        }

        public object Clone()
        {
            var result = MemberwiseClone() as CustomerOrderAggregate;
            result.Order = Order?.Clone() as CustomerOrder;
            result.Currency = Currency?.Clone() as Currency;
            result.MatchedLineItemIds = MatchedLineItemIds?.ToList();
            return result;
        }
    }
}
