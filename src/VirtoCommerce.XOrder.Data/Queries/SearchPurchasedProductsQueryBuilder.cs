using Microsoft.AspNetCore.Authorization;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.Xapi.Core.Services;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Data.Queries.BaseQueries;

namespace VirtoCommerce.XOrder.Data.Queries;

public class SearchPurchasedProductsQueryBuilder : BaseSearchPurchasedProductsQueryBuilder<SearchCustomerPurchasedProductsQuery>
{
    protected override string Name => "purchasedProducts";

    public SearchPurchasedProductsQueryBuilder(IAuthorizationService authorizationService, ICurrencyService currencyService, IUserManagerCore userManagerCore)
        : base(authorizationService, currencyService, userManagerCore)
    {
    }
}
