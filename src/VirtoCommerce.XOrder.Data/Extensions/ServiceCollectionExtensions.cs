using System;
using GraphQL.DI;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VirtoCommerce.FileExperienceApi.Core.Authorization;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.Xapi.Core.Pipelines;
using VirtoCommerce.XCart.Core.Models;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Data.Index;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Services;
using VirtoCommerce.XOrder.Data.Authorization;
using VirtoCommerce.XOrder.Data.Middlewares;
using VirtoCommerce.XOrder.Data.Services;

namespace VirtoCommerce.XOrder.Data.Extensions
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddXOrder(this IServiceCollection services, IGraphQLBuilder graphQLBuilder)
        {
            services.AddSingleton<ScopedSchemaFactory<DataAssemblyMarker>>();
            services.TryAddSingleton(TimeProvider.System);

            services.AddSingleton<IXOrderMapper, XOrderMapper>();
            services.AddTransient<ICustomerOrderAggregateRepository, CustomerOrderAggregateRepository>();
            services.AddSingleton<IAuthorizationHandler, CanAccessOrderAuthorizationHandler>();
            services.AddSingleton<IAuthorizationHandler, CanChangeOrderStatusAuthorizationHandler>();
            services.AddSingleton<IAuthorizationHandler, CanManageOrderPaymentsAuthorizationHandler>();
            services.AddSingleton<IFileAuthorizationRequirementFactory, OrderFileAuthorizationRequirementFactory>();

            services.AddTransient<CustomerOrderAggregate>();
            services.AddTransient<Func<CustomerOrderAggregate>>(provider => () => provider.CreateScope().ServiceProvider.GetRequiredService<CustomerOrderAggregate>());

            services.AddPipeline<PromotionEvaluationContextCartMap>(builder =>
            {
                builder.AddMiddleware(typeof(EvalPromoContextOrderMiddleware));
            });

            services.AddPipeline<ShipmentContextCartMap>(builder =>
            {
                builder.AddMiddleware(typeof(ShipmentContextMiddleware));
            });

            services.AddPipeline<SearchProductResponse>(builder =>
            {
                builder.AddMiddleware(typeof(EvalProductIsPurchasedMiddleware));
            });

            services.AddPipeline<IndexSearchRequestBuilder>(builder =>
            {
                builder.AddMiddleware(typeof(EvalPurchasedBeforeFilter));
            });

            services.AddPipeline<ExternalOrderProducts>();

            services.AddScoped<IOrderProductResolver, OrderProductResolver>();
            services.AddTransient<IPurchasedProductCatalogService, PurchasedProductCatalogService>();
            services.AddTransient<IOrderPaymentMethodsService, OrderPaymentMethodsService>();

            return services;
        }
    }
}
