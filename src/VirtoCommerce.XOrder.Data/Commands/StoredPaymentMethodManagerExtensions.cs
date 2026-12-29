using System.Threading.Tasks;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.PaymentModule.Core.Model.StoredCredentials;
using VirtoCommerce.PaymentModule.Core.Services;
using VirtoCommerce.PaymentModule.Model.Requests;

namespace VirtoCommerce.XOrder.Data.Commands
{
    internal static class StoredPaymentMethodManagerExtensions
    {
        public const string CardMustBeSavedMessage = "This order can only be paid with a card that can be saved. Choose a card payment method.";

        /// <summary>
        /// An order that must leave a saved card behind (e.g. one with a subscription) can't be paid with a method that
        /// can't save one, even when the payment was switched to it before the rule applied.
        /// </summary>
        public static async Task<bool> CanPayAsRequiredAsync(this IStoredPaymentMethodManager manager, PaymentIn payment, IStoredCredentialPaymentRequest request, StoredPaymentContext context)
        {
            if (payment.PaymentMethod is ISupportStoredCredentialFlow || request.StoredPaymentMethod != null)
            {
                return true;
            }

            var requirement = await manager.GetRequirementAsync(context);
            return requirement?.IsRequired != true;
        }
    }
}
