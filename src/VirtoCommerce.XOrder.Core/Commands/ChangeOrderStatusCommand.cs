using VirtoCommerce.Xapi.Core.Infrastructure;

namespace VirtoCommerce.XOrder.Core.Commands
{
    public class ChangeOrderStatusCommand : ICommand<bool>
    {
        public string OrderId { get; set; }
        public string Status { get; set; }

        /// <summary>
        /// When true, only the storefront status transitions are allowed (by default: New or Pending to Cancelled).
        /// Not part of the GraphQL input: the changeOrderStatus mutation sets it to true for callers who do not meet
        /// CanChangeOrderStatusAuthorizationRequirement for the order. Code that sends the command directly
        /// leaves it false and can set any status from the Order.Status list.
        /// </summary>
        public bool RestrictToStorefrontTransitions { get; set; }
    }
}
