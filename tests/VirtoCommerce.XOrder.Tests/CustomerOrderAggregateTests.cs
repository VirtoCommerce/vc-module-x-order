using FluentAssertions;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.XOrder.Core;
using Xunit;

namespace VirtoCommerce.XOrder.Tests;

public class CustomerOrderAggregateTests
{
    [Fact]
    public void Clone_MatchedLineItemIds_AreCopied()
    {
        var aggregate = new CustomerOrderAggregate(null, null).GrabCustomerOrder(new CustomerOrder { Id = "order-1" }, null, null, null);
        aggregate.MatchedLineItemIds = ["line-1"];

        var clone = (CustomerOrderAggregate)aggregate.Clone();
        aggregate.MatchedLineItemIds.Add("line-2");

        clone.MatchedLineItemIds.Should().Equal("line-1");
    }
}
