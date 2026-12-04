using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Commands
{
    public class AddOrUpdateOrderPaymentCommand : ICommand<CustomerOrderAggregate>
    {
        public string OrderId { get; set; }

        public ExpOrderPayment Payment { get; set; }

        /// <summary>
        /// When true, the storefront payment rules apply: the amount, fee, currency and outer id are set by the server,
        /// only New or Custom payments of an open order can be changed, and the number of payments per order is limited.
        /// Not part of the GraphQL input: the addOrUpdateOrderPayment mutation sets it to true for callers who do not meet
        /// CanManageOrderPaymentsAuthorizationRequirement for the order. Code that sends the command directly leaves it false.
        /// </summary>
        public bool RestrictToStorefrontRules { get; set; }
    }
}
