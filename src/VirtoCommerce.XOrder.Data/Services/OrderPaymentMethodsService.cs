using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.Search;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.XOrder.Core.Services;

namespace VirtoCommerce.XOrder.Data.Services
{
    public class OrderPaymentMethodsService : IOrderPaymentMethodsService
    {
        private readonly IPaymentMethodsSearchService _paymentMethodsSearchService;
        private readonly IStoredPaymentMethodManager _storedPaymentMethodManager;

        public OrderPaymentMethodsService(IPaymentMethodsSearchService paymentMethodsSearchService, IStoredPaymentMethodManager storedPaymentMethodManager)
        {
            _paymentMethodsSearchService = paymentMethodsSearchService;
            _storedPaymentMethodManager = storedPaymentMethodManager;
        }

        public virtual async Task<IList<PaymentMethod>> GetAvailablePaymentMethodsAsync(CustomerOrder order)
        {
            if (order == null)
            {
                return [];
            }

            var criteria = AbstractTypeFactory<PaymentMethodsSearchCriteria>.TryCreateInstance();
            criteria.IsActive = true;
            criteria.StoreId = order.StoreId;
            var methods = (await _paymentMethodsSearchService.SearchAsync(criteria)).Results ?? [];

            if (methods.Count == 0 || !await RequiresSavedCardAsync(order))
            {
                return methods;
            }

            return methods.Where(x => x is ISupportStoredCredentialFlow).ToList();
        }

        /// <summary>
        /// Whether paying the order must save the card, e.g. because the order started a subscription: then a method
        /// that can't save one (cash, points, invoice) would leave the subscription without a card to charge.
        /// </summary>
        public virtual async Task<bool> RequiresSavedCardAsync(CustomerOrder order)
        {
            if (string.IsNullOrEmpty(order?.Id))
            {
                return false;
            }

            var context = new StoredPaymentContext
            {
                StoreId = order.StoreId,
                CustomerId = order.CustomerId,
                OrganizationId = order.OrganizationId,
                OrderId = order.Id,
            };

            var requirement = await _storedPaymentMethodManager.GetRequirementAsync(context);
            return requirement?.IsRequired == true;
        }
    }
}
