using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
using GraphQL.Execution;
using GraphQL.Resolvers;
using GraphQL.Types;
using Moq;
using VirtoCommerce.MarketingModule.Core.Model.Promotions;
using VirtoCommerce.MarketingModule.Core.Model.Promotions.Search;
using VirtoCommerce.MarketingModule.Core.Search;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Schemas;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Schemas;

public class CustomerOrderTypeTests
{
    private const string OrderId = "order-1";

    [Theory]
    [InlineData]
    [InlineData("SAVE10")]
    [InlineData("SAVE10", "FREESHIP")]
    public async Task Coupons_ReturnsCodesUsedInOrder(params string[] couponCodes)
    {
        var result = await ExecuteOrderQueryAsync("{ order { coupons } }", couponCodes);

        result.Errors.Should().BeNullOrEmpty();

        var data = (IDictionary<string, object>)((RootExecutionNode)result.Data).ToValue();
        var order = data["order"].Should().BeAssignableTo<IDictionary<string, object>>().Subject;
        order["coupons"].Should().BeAssignableTo<IEnumerable<object>>().Which.Should().Equal(couponCodes);
    }

    private static Task<ExecutionResult> ExecuteOrderQueryAsync(string query, string[] couponCodes)
    {
        var usageSearchService = new Mock<IPromotionUsageSearchService>();
        usageSearchService
            .Setup(x => x.SearchAsync(
                It.Is<PromotionUsageSearchCriteria>(c => c.ObjectId == OrderId && c.ObjectType == nameof(CustomerOrder)),
                It.IsAny<bool>()))
            .ReturnsAsync(new PromotionUsageSearchResult
            {
                Results = couponCodes.Select(x => new PromotionUsage { CouponCode = x }).ToList(),
                TotalCount = couponCodes.Length,
            });

        var aggregate = new CustomerOrderAggregate(null, usageSearchService.Object)
            .GrabCustomerOrder(new CustomerOrder { Id = OrderId }, null, null, null);

        // Only the field under test is exposed, so the schema does not need the dependencies of every nested order type
        var orderType = new ObjectGraphType<CustomerOrderAggregate> { Name = "CustomerOrderType" };
        orderType.AddField(new CustomerOrderType(null, null, null, null).Fields.Single(x => x.Name == "coupons"));

        var queryType = new ObjectGraphType { Name = "Query" };
        queryType.AddField(new FieldType
        {
            Name = "order",
            ResolvedType = orderType,
            Resolver = new FuncFieldResolver<CustomerOrderAggregate>(_ => aggregate),
        });

        return new DocumentExecuter().ExecuteAsync(options =>
        {
            options.Schema = new Schema { Query = queryType };
            options.Query = query;
        });
    }
}
