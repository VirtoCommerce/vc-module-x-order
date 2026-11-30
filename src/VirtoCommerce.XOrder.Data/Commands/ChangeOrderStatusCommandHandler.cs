using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GraphQL;
using MediatR;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Services;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;
using OrderStatus = VirtoCommerce.OrdersModule.Core.ModuleConstants.CustomerOrderStatus;

namespace VirtoCommerce.XOrder.Data.Commands
{
    public class ChangeOrderStatusCommandHandler : IRequestHandler<ChangeOrderStatusCommand, bool>
    {
        /// <summary>
        /// Status changes a storefront caller (not an order manager) may make: current status → allowed new statuses.
        /// </summary>
        protected static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> StorefrontTransitions = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [OrderStatus.New] = Array.AsReadOnly([OrderStatus.Cancelled]),
            [OrderStatus.Pending] = Array.AsReadOnly([OrderStatus.Cancelled]),
        }.AsReadOnly();

        private readonly ICustomerOrderAggregateRepository _customerOrderAggregateRepository;
        private readonly ICustomerOrderService _customerOrderService;
        private readonly ISettingsManager _settingsManager;

        public ChangeOrderStatusCommandHandler(
            ICustomerOrderService customerOrderService,
            ICustomerOrderAggregateRepository customerOrderAggregateRepository,
            ISettingsManager settingsManager)
        {
            _customerOrderService = customerOrderService;
            _customerOrderAggregateRepository = customerOrderAggregateRepository;
            _settingsManager = settingsManager;
        }

        public virtual async Task<bool> Handle(ChangeOrderStatusCommand request, CancellationToken cancellationToken)
        {
            var orderAggregate = await _customerOrderAggregateRepository.GetOrderByIdAsync(request.OrderId)
                ?? throw new ExecutionError($"Order does not exist, ID: '{request.OrderId}'") { Code = Constants.ValidationErrorCode };

            var currentStatus = orderAggregate.Order.Status;
            var newStatus = request.Status;

            var allowedStatuses = await GetAllowedStatusesAsync();
            if (string.IsNullOrEmpty(newStatus) || !allowedStatuses.Contains(newStatus, StringComparer.Ordinal))
            {
                throw new ExecutionError("The order status is not in the list of order statuses.") { Code = Constants.ValidationErrorCode };
            }

            if (string.Equals(currentStatus, newStatus, StringComparison.Ordinal))
            {
                return true;
            }

            if (request.RestrictToStorefrontTransitions && !IsStorefrontTransitionAllowed(currentStatus, newStatus))
            {
                throw new ExecutionError($"Changing the order status from '{currentStatus}' to '{newStatus}' is not allowed.") { Code = Constants.ValidationErrorCode };
            }

            orderAggregate.ChangeOrderStatus(newStatus);
            await _customerOrderService.SaveChangesAsync([orderAggregate.Order]);

            return true;
        }

        /// <summary>
        /// Values of the Order.Status dictionary setting, the only statuses an order can be changed to.
        /// </summary>
        protected virtual async Task<IList<string>> GetAllowedStatusesAsync()
        {
            var setting = await _settingsManager.GetObjectSettingAsync(OrderSettings.OrderStatus.Name);

            return (setting?.AllowedValues ?? OrderSettings.OrderStatus.AllowedValues ?? [])
                .Select(x => x?.ToString())
                .Where(x => !string.IsNullOrEmpty(x))
                .ToList();
        }

        /// <summary>
        /// Status transitions a storefront caller may make. Override to allow more.
        /// </summary>
        protected virtual bool IsStorefrontTransitionAllowed(string currentStatus, string newStatus)
        {
            return currentStatus != null &&
                StorefrontTransitions.TryGetValue(currentStatus, out var targets) &&
                targets.Contains(newStatus, StringComparer.Ordinal);
        }
    }
}
