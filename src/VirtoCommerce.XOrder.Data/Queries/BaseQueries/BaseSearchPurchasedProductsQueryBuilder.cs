using System.Linq;
using System.Threading.Tasks;
using GraphQL;
using GraphQL.Types;
using GraphQL.Types.Relay;
using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.Xapi.Core.BaseQueries;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Helpers;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Schemas;
using VirtoCommerce.XOrder.Data.Authorization;
using static VirtoCommerce.Xapi.Core.ModuleConstants;

namespace VirtoCommerce.XOrder.Data.Queries.BaseQueries;

public abstract class BaseSearchPurchasedProductsQueryBuilder<TQuery> : QueryBuilder<TQuery, SearchPurchasedProductsResponse, PurchasedProductType>
    where TQuery : SearchPurchasedProductsQuery
{
    private readonly ICurrencyService _currencyService;
    private readonly IUserManagerCore _userManagerCore;

    protected BaseSearchPurchasedProductsQueryBuilder(
        IAuthorizationService authorizationService,
        ICurrencyService currencyService,
        IUserManagerCore userManagerCore)
        : base(authorizationService)
    {
        _currencyService = currencyService;
        _userManagerCore = userManagerCore;
    }

    protected override FieldType GetFieldType()
    {
        var builder = GraphTypeExtensionHelper
            .CreateConnection<PurchasedProductType, EdgeType<PurchasedProductType>, PurchasedProductConnectionType<PurchasedProductType>, object>(Name)
            .PageSize(Connections.DefaultPageSize);

        ConfigureArguments(builder.FieldType);

        builder.ResolveAsync(async context =>
        {
            var (query, response) = await Resolve(context);
            return new PurchasedProductConnection<ExpPurchasedProduct>(response.Results, query.Skip, query.Take, response.TotalCount)
            {
                QuickFilters = response.QuickFilters,
                TermFacets = response.TermFacets,
            };
        });

        return builder.FieldType;
    }

    protected override async Task BeforeMediatorSend(IResolveFieldContext<object> context, TQuery request)
    {
        await Authorize(context, request, new CanAccessOrderAuthorizationRequirement());

        request.IncludeFields = context.SubFields?.Values.GetAllNodesPaths(context).ToArray() ?? [];

        context.CopyArgumentsToUserContext();
        var allCurrencies = await _currencyService.GetAllCurrenciesAsync();
        context.SetCurrencies(allCurrencies, request.CultureName);

        await base.BeforeMediatorSend(context, request);
    }

    protected override async Task Authorize(IResolveFieldContext context, object resource, IAuthorizationRequirement requirement)
    {
        await _userManagerCore.CheckCurrentUserState(context, allowAnonymous: false);

        await base.Authorize(context, resource, requirement);
    }
}
