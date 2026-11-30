using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.XOrder.Core.Commands
{
    public class ChangeOrderStatusCommand : ICommand<bool>
    {
        public string OrderId { get; set; }
        public string Status { get; set; }

        /// <summary>
        /// Set by the server, not by the GraphQL input: true when the caller meets
        /// CanChangeOrderStatusAuthorizationRequirement for the order (by default: an Administrator or a user with
        /// the global order:update permission). Such callers may set any status from the Order.Status list
        /// on orders they can access; other callers are limited to the storefront transitions.
        /// </summary>
        public bool AllowAnyTransition { get; set; }
    }
}
