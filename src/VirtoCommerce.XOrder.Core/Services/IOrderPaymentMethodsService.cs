using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;

namespace VirtoCommerce.XOrder.Core.Services
{
    /// <summary>
    /// The payment methods an order can be paid with, the same for the methods the storefront offers
    /// (<c>availablePaymentMethods</c>) and the methods a payment may be switched to (<c>addOrUpdateOrderPayment</c>).
    /// </summary>
    public interface IOrderPaymentMethodsService
    {
        /// <summary>
        /// The active payment methods of the order's store. When the order must leave a saved card behind (e.g. a
        /// subscription of the order will charge it later), only the methods that can save a card.
        /// </summary>
        Task<IList<PaymentMethod>> GetAvailablePaymentMethodsAsync(CustomerOrder order);

        /// <summary>
        /// Whether paying the order must save the card, e.g. because a subscription of the order will charge it later.
        /// The payment saves it then whatever the storefront sends, so the storefront shows saving as required.
        /// </summary>
        Task<bool> RequiresSavedCardAsync(CustomerOrder order);
    }
}
