using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Commands
{
    public class InitializePaymentCommand : PaymentCommandBase, ICommand<InitializePaymentResult>
    {
        /// <summary>
        /// The signed-in user who pays, set by the server from the request context; empty for a guest. A payment method that
        /// asks the provider to save the card when the payment starts saves it for this user. Not taken from the GraphQL input.
        /// </summary>
        public string UserId { get; set; }
    }
}
