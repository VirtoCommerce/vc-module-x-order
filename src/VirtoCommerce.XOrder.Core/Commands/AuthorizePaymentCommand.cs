using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Commands
{
    public class AuthorizePaymentCommand : PaymentCommandBase, ICommand<AuthorizePaymentResult>
    {
        /// <summary>
        /// The signed-in user who pays, set by the server from the request context; empty for a guest. A card saved by the
        /// payment goes to this user, and only this user's saved cards can pay. Not taken from the GraphQL input.
        /// </summary>
        public string UserId { get; set; }
    }
}
