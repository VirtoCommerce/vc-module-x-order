using System;
using System.Threading.Tasks;
using GraphQL;
using GraphQL.Builders;
using GraphQL.Resolvers;
using GraphQL.Types;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Platform.Core.DistributedLock;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Security.Authorization;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XCart.Core;
using VirtoCommerce.XCart.Core.Queries;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Commands;
using VirtoCommerce.XOrder.Core.Extensions;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Schemas;
using VirtoCommerce.XOrder.Data.Authorization;
using static VirtoCommerce.Xapi.Core.ModuleConstants;
using XOrderSettings = VirtoCommerce.XOrder.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Data.Schemas
{
    public class OrderSchema : ISchemaBuilder
    {
        public const string _commandName = "command";

        private readonly ICurrencyService _currencyService;
        private readonly IAuthorizationService _authorizationService;
        private readonly ICustomerOrderService _customerOrderService;
        private readonly IUserManagerCore _userManagerCore;

        public OrderSchema(
            ICurrencyService currencyService,
            IAuthorizationService authorizationService,
            ICustomerOrderService customerOrderService,
            IUserManagerCore userManagerCore)
        {
            _currencyService = currencyService;
            _authorizationService = authorizationService;
            _customerOrderService = customerOrderService;
            _userManagerCore = userManagerCore;
        }

        [Obsolete("Use the constructor without IMediator. The mediator is resolved from context.RequestServices per request.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
        public OrderSchema(
            IMediator mediator,
            ICurrencyService currencyService,
            IAuthorizationService authorizationService,
            ICustomerOrderService customerOrderService,
            IUserManagerCore userManagerCore)
            : this(currencyService, authorizationService, customerOrderService, userManagerCore)
        {
        }

        public void Build(ISchema schema)
        {
            ValueConverter.Register<ExpOrderAddress, Optional<ExpOrderAddress>>(x => new Optional<ExpOrderAddress>(x));

            _ = schema.Query.AddField(new FieldType
            {
                Name = "order",
                Arguments = AbstractTypeFactory<OrderQueryArguments>.TryCreateInstance(),
                Type = GraphTypeExtensionHelper.GetActualType<CustomerOrderType>(),
                Resolver = new FuncFieldResolver<object>(async context =>
                {
                    var request = context.ExtractQuery<GetOrderQuery>();

                    context.CopyArgumentsToUserContext();
                    var orderAggregate = await context.GetMediator().Send(request);

                    if (orderAggregate == null)
                    {
                        return null;
                    }

                    await AuthorizeAsync(context, orderAggregate.Order, allowAnonymous: false);

                    var allCurrencies = await _currencyService.GetAllCurrenciesAsync();
                    //Store all currencies in the user context for future resolve in the schema types
                    context.SetCurrencies(allCurrencies, request.CultureName);

                    //store order aggregate in the user context for future usage in the graph types resolvers
                    context.SetExpandedObjectGraph(orderAggregate);

                    return orderAggregate;
                })
            });

            var paymentsConnectionBuilder = GraphTypeExtensionHelper
                .CreateConnection<PaymentInType, object>("payments")
                .PageSize(Connections.DefaultPageSize)
                .OrderArguments();

            paymentsConnectionBuilder.ResolveAsync(async context => await ResolvePaymentsConnectionAsync(context));
            schema.Query.AddField(paymentsConnectionBuilder.FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<object, CustomerOrderAggregate>
                            .Create("createOrderFromCart", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputCreateOrderFromCartType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<CreateOrderFromCartCommand>();
                                var command = context.GetArgument(type, _commandName) as CreateOrderFromCartCommand;

                                // check anonymous access to order create
                                var cartAggregate = await GetCartAggregateAsync(context, command.CartId);
                                var createAnonymousOrderEnabled = cartAggregate.Store.Settings.GetValue<bool>(XOrderSettings.CreateAnonymousOrder);
                                await AuthorizeAsync(context, cartAggregate.Cart, allowAnonymous: createAnonymousOrderEnabled);

                                // One order per cart at a time: a parallel request waits, then fails cart validation because the cart was emptied.
                                var distributedLock = context.RequestServices.GetRequiredService<IDistributedLock>();
                                await using var lockHandle = await distributedLock.AcquireForGraphQLAsync(GetCreateOrderFromCartLockKey(command.CartId), context);

                                var response = await context.GetMediator().Send(command);
                                context.SetExpandedObjectGraph(response);
                                return response;
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<object, bool>
                            .Create("changeOrderStatus", typeof(BooleanGraphType))
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputChangeOrderStatusType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<ChangeOrderStatusCommand>();
                                var command = (ChangeOrderStatusCommand)context.GetArgument(type, _commandName);
                                // Changing the order status requires a signed-in user.
                                var order = await CheckAuthAsync(context, command.OrderId, allowAnonymous: false);

                                // Users who meet CanChangeOrderStatusAuthorizationRequirement can set any status; other users get the storefront transitions.
                                var changeStatusResult = await _authorizationService.AuthorizeAsync(context.GetCurrentPrincipal(), order, new CanChangeOrderStatusAuthorizationRequirement());
                                command.RestrictToStorefrontTransitions = !changeStatusResult.Succeeded;

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<object, InitializePaymentResult>
                            .Create("initializePayment", typeof(InitializePaymentResultType))
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputInitializePaymentType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<InitializePaymentCommand>();

                                var command = (InitializePaymentCommand)context.GetArgument(type, _commandName);
                                await CheckAuthAsync(context, command.OrderId);
                                command.UserId = context.IsAuthenticated() ? context.GetCurrentUserId() : null;

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<object, AuthorizePaymentResult>
                            .Create("authorizePayment", typeof(AuthorizePaymentResultType))
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputAuthorizePaymentType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<AuthorizePaymentCommand>();

                                var command = (AuthorizePaymentCommand)context.GetArgument(type, _commandName);
                                var order = await CheckAuthAsync(context, command.OrderId);
                                command.UserId = context.IsAuthenticated() ? context.GetCurrentUserId() : null;

                                // One charge per order at a time: a parallel request waits, then fails validation because the payment is already finished.
                                // The lock is shared with payment changes, so the amount can't change during the charge.
                                var distributedLock = context.RequestServices.GetRequiredService<IDistributedLock>();
                                await using var lockHandle = await distributedLock.AcquireForGraphQLAsync(GetOrderPaymentLockKey(order.Id), context);

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);


            _ = schema.Mutation.AddField(FieldBuilder<CustomerOrderAggregate, CustomerOrderAggregate>
                            .Create("updateOrderDynamicProperties", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputUpdateOrderDynamicPropertiesType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<UpdateOrderDynamicPropertiesCommand>();
                                var command = (UpdateOrderDynamicPropertiesCommand)context.GetArgument(type, _commandName);
                                await CheckAuthAsync(context, command.OrderId);

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<CustomerOrderAggregate, CustomerOrderAggregate>
                            .Create("updateOrderItemDynamicProperties", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputUpdateOrderItemDynamicPropertiesType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<UpdateOrderItemDynamicPropertiesCommand>();
                                var command = (UpdateOrderItemDynamicPropertiesCommand)context.GetArgument(type, _commandName);
                                await CheckAuthAsync(context, command.OrderId);

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<CustomerOrderAggregate, CustomerOrderAggregate>
                            .Create("updateOrderPaymentDynamicProperties", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputUpdateOrderPaymentDynamicPropertiesType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<UpdateOrderPaymentDynamicPropertiesCommand>();
                                var command = (UpdateOrderPaymentDynamicPropertiesCommand)context.GetArgument(type, _commandName);
                                await CheckAuthAsync(context, command.OrderId);

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<CustomerOrderAggregate, CustomerOrderAggregate>
                            .Create("updateOrderShipmentDynamicProperties", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputUpdateOrderShipmentDynamicPropertiesType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<UpdateOrderShipmentDynamicPropertiesCommand>();
                                var command = (UpdateOrderShipmentDynamicPropertiesCommand)context.GetArgument(type, _commandName);
                                await CheckAuthAsync(context, command.OrderId);

                                return await context.GetMediator().Send(command);
                            })
                            .FieldType);

            _ = schema.Mutation.AddField(FieldBuilder<CustomerOrderAggregate, CustomerOrderAggregate>
                            .Create("addOrUpdateOrderPayment", GraphTypeExtensionHelper.GetActualType<CustomerOrderType>())
                            .Argument(GraphTypeExtensionHelper.GetActualComplexType<NonNullGraphType<InputAddOrUpdateOrderPaymentType>>(), _commandName)
                            .ResolveAsync(async context =>
                            {
                                var type = GenericTypeHelper.GetActualType<AddOrUpdateOrderPaymentCommand>();
                                var command = (AddOrUpdateOrderPaymentCommand)context.GetArgument(type, _commandName);
                                var order = await CheckAuthAsync(context, command.OrderId);

                                // Users who meet CanManageOrderPaymentsAuthorizationRequirement manage payments freely; other users get the storefront payment rules.
                                var managePaymentsResult = await _authorizationService.AuthorizeAsync(context.GetCurrentPrincipal(), order, new CanManageOrderPaymentsAuthorizationRequirement());
                                command.RestrictToStorefrontRules = !managePaymentsResult.Succeeded;

                                // One payment change per order at a time, so the storefront payment rules are checked against the latest order.
                                var distributedLock = context.RequestServices.GetRequiredService<IDistributedLock>();
                                await using var lockHandle = await distributedLock.AcquireForGraphQLAsync(GetOrderPaymentLockKey(order.Id), context);

                                var response = await context.GetMediator().Send(command);

                                context.SetExpandedObjectGraph(response);

                                return response;
                            })
                            .FieldType);
        }

        private async Task<object> ResolvePaymentsConnectionAsync(IResolveConnectionContext<object> context)
        {
            var query = context.ExtractQuery<SearchPaymentsQuery>();
            await AuthorizeAsync(context, query, allowAnonymous: true);

            context.UserContext.Add(nameof(Currency.CultureName).ToCamelCase(), query.CultureName);

            var response = await context.GetMediator().Send(query);

            foreach (var payment in response.Results)
            {
                context.SetExpandedObjectGraph(payment);
            }

            var allCurrencies = await _currencyService.GetAllCurrenciesAsync();
            //Store all currencies in the user context for future resolve in the schema types
            context.SetCurrencies(allCurrencies, query.CultureName);

            return new PagedConnection<PaymentIn>(response.Results, query.Skip, query.Take, response.TotalCount);
        }

        private static string GetCreateOrderFromCartLockKey(string cartId)
        {
            return $"{nameof(CreateOrderFromCartCommand)}:{cartId}";
        }

        // Takes the ID of the loaded order, because the posted one can differ in letter case.
        private static string GetOrderPaymentLockKey(string orderId)
        {
            return $"{nameof(AddOrUpdateOrderPaymentCommand)}:{orderId}";
        }

        private async Task<CustomerOrder> CheckAuthAsync(IResolveFieldContext context, string orderId, bool allowAnonymous = true)
        {
            var order = await _customerOrderService.GetByIdAsync(orderId)
                ?? throw new ArgumentException($"Order does not exist, ID: '{orderId}'", nameof(orderId));

            await AuthorizeAsync(context, order, allowAnonymous);

            return order;
        }

        private async Task<CartAggregate> GetCartAggregateAsync(IResolveFieldContext context, string cartId)
        {
            var cart = await context.GetMediator().Send(new GetCartByIdQuery { CartId = cartId })
                ?? throw new ArgumentException($"Cart does not exist, ID: '{cartId}'", nameof(cartId));

            return cart;
        }

        private async Task AuthorizeAsync(IResolveFieldContext context, object resource, bool allowAnonymous)
        {
            await _userManagerCore.CheckCurrentUserState(context, allowAnonymous);
            var authorizationResult = await _authorizationService.AuthorizeAsync(context.GetCurrentPrincipal(), resource, new CanAccessOrderAuthorizationRequirement());

            if (!authorizationResult.Succeeded)
            {
                throw !allowAnonymous || context.IsAuthenticated()
                    ? AuthorizationError.Forbidden()
                    : AuthorizationError.AnonymousAccessDenied();
            }
        }
    }
}
