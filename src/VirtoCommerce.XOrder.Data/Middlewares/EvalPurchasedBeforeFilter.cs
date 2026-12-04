using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using PipelineNet.Middleware;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.XCatalog.Data.Index;
using static VirtoCommerce.OrdersModule.Core.ModuleConstants;

namespace VirtoCommerce.XOrder.Data.Middlewares;

public class EvalPurchasedBeforeFilter : IAsyncMiddleware<IndexSearchRequestBuilder>
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public EvalPurchasedBeforeFilter(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    [Obsolete("Use the constructor with IHttpContextAccessor. Without it, the isPurchased filter matches no products.", DiagnosticId = "VC0015", UrlFormat = "https://docs.virtocommerce.org/products/products-virto3-versions")]
    public EvalPurchasedBeforeFilter()
    {
        // Kept for derived classes built against the parameterless constructor; no caller access, so no purchase history is read.
    }

    public async Task Run(IndexSearchRequestBuilder parameter, Func<IndexSearchRequestBuilder, Task> next)
    {
        // Without access to the user's purchase history, the isPurchased filter stays as is and matches no products.
        if (CanReadPurchasedProducts(parameter.UserId) && !string.IsNullOrEmpty(parameter.StoreId) &&
           parameter.Filter is AndFilter andFilter && !andFilter.ChildFilters.IsNullOrEmpty())
        {
            var purchasedBeforeFilter = andFilter.ChildFilters.OfType<TermFilter>().FirstOrDefault(x => x.FieldName == "isPurchased");
            if (purchasedBeforeFilter != null)
            {
                // remove this special filter
                andFilter.ChildFilters.Remove(purchasedBeforeFilter);

                // add new filter
                var filterName = $"{PurchasedProductDocumentPrefix}_{parameter.StoreId}";
                parameter.AddTermFilter(filterName, parameter.UserId);

                UpdateAggregations(parameter, andFilter, filterName);
            }
        }

        await next(parameter);
    }

    /// <summary>
    /// Whether the request may filter by the purchase history of <paramref name="userId"/>: by default the signed-in user's own, or anyone's for an Administrator.
    /// </summary>
    protected virtual bool CanReadPurchasedProducts(string userId)
    {
        return PurchasedProductsAccess.CanReadPurchasedProducts(_httpContextAccessor, userId);
    }

    private static void UpdateAggregations(IndexSearchRequestBuilder parameter, AndFilter andFilter, string filterName)
    {
        foreach (var aggregation in parameter.Aggregations)
        {
            if (aggregation.Filter is not AndFilter aggregationFilter)
            {
                continue;
            }

            var purchasedBeforeAggregationFilter = aggregationFilter.ChildFilters.OfType<TermFilter>().FirstOrDefault(x => x.FieldName == "isPurchased");
            if (purchasedBeforeAggregationFilter != null)
            {
                aggregationFilter.ChildFilters.Remove(purchasedBeforeAggregationFilter);

                purchasedBeforeAggregationFilter = andFilter.ChildFilters.OfType<TermFilter>().FirstOrDefault(x => x.FieldName == filterName);
                if (purchasedBeforeAggregationFilter != null)
                {
                    var clonedFitler = purchasedBeforeAggregationFilter.CloneTyped();
                    aggregationFilter.ChildFilters.Add(clonedFitler);
                }
            }
        }
    }
}
