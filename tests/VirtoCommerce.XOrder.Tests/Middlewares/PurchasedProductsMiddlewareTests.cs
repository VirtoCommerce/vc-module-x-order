using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Moq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Core;
using VirtoCommerce.Platform.Core.Security;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XCatalog.Data.Index;
using VirtoCommerce.XOrder.Data.Middlewares;
using VirtoCommerce.XOrder.Tests.Helpers;
using Xunit;
using static VirtoCommerce.OrdersModule.Core.ModuleConstants;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Tests.Middlewares;

[Collection(UserIdClaimTypesCollection.Name)]
public class PurchasedProductsMiddlewareTests
{
    private const string StoreId = "store-1";
    private const string CallerId = "caller";
    private const string VictimId = "victim";
    private const string ProductId = "product-1";


    public PurchasedProductsMiddlewareTests()
    {
        ClaimsPrincipalExtensions.UserIdClaimTypes = ["name"];
    }

    public static TheoryData<string, string, bool> Cases => new()
    {
        { "customer", CallerId, true },
        { "customer", VictimId, false },
        { "anonymous", VictimId, false },
        { "administrator", VictimId, true },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EvalProductIsPurchased_ReadsOnlyAllowedPurchaseHistory(string callerCase, string queryUserId, bool expected)
    {
        var caller = GetCaller(callerCase);
        var purchasedProductsServiceMock = new Mock<IPurchasedProductsService>();
        purchasedProductsServiceMock
            .Setup(x => x.GetPurchasedProductsAsync(It.IsAny<PurchasedProductsRequest>()))
            .ReturnsAsync(new PurchasedProductsResult { ProductIds = [ProductId] });

        var store = new Store
        {
            Id = StoreId,
            Settings = [new ObjectSettingEntry(OrderSettings.PurchasedProductStoreFilter) { Value = true }],
        };

        var response = new SearchProductResponse
        {
            Store = store,
            Query = new SearchProductQuery { StoreId = StoreId, UserId = queryUserId, IncludeFields = ["items.isPurchased"] },
            Results = [new ExpProduct { IndexedProduct = new CatalogProduct { Id = ProductId } }],
        };

        var middleware = new EvalProductIsPurchasedMiddleware(purchasedProductsServiceMock.Object, Mock.Of<IStoreService>(), Accessor(caller));

        await middleware.Run(response, _ => Task.CompletedTask);

        response.Results.Single().IsPurchased.Should().Be(expected);
        purchasedProductsServiceMock.Verify(
            x => x.GetPurchasedProductsAsync(It.Is<PurchasedProductsRequest>(r => r.UserId == queryUserId)),
            expected ? Times.Once : Times.Never);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EvalPurchasedBeforeFilter_FiltersOnlyByAllowedPurchaseHistory(string callerCase, string builderUserId, bool expected)
    {
        var caller = GetCaller(callerCase);
        var builder = new IndexSearchRequestBuilder()
            .WithStoreId(StoreId)
            .WithUserId(builderUserId)
            .AddTermFilter("isPurchased", "true");

        var middleware = new EvalPurchasedBeforeFilter(Accessor(caller));

        await middleware.Run(builder, _ => Task.CompletedTask);

        var termFilters = ((AndFilter)builder.Filter).ChildFilters.OfType<TermFilter>().ToList();
        var purchasedFilter = termFilters.FirstOrDefault(x => x.FieldName == $"{PurchasedProductDocumentPrefix}_{StoreId}");

        if (expected)
        {
            purchasedFilter.Should().NotBeNull();
            purchasedFilter!.Values.Should().Equal(builderUserId);
        }
        else
        {
            // The isPurchased placeholder is left as is: no index field has that name, so it matches no products.
            purchasedFilter.Should().BeNull();
            termFilters.Should().Contain(x => x.FieldName == "isPurchased");
        }
    }

    private static ClaimsPrincipal GetCaller(string callerCase)
    {
        return callerCase switch
        {
            "customer" => Caller(),
            "administrator" => Caller(new Claim(ClaimTypes.Role, PlatformConstants.Security.SystemRoles.Administrator)),
            _ => new ClaimsPrincipal(new ClaimsIdentity()),
        };
    }

    private static ClaimsPrincipal Caller(params Claim[] claims)
    {
        return new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", CallerId), .. claims], "Bearer"));
    }

    private static HttpContextAccessor Accessor(ClaimsPrincipal user)
    {
        return new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } };
    }
}
