using System.Collections.Generic;
using System.Security.Claims;
using FluentAssertions;
using GraphQL.Builders;
using GraphQL.Execution;
using Moq;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core.Queries;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Queries;

public class SearchPurchasedProductsQueryTests
{
    [Theory]
    [InlineData(null, 20)]
    [InlineData(5, 5)]
    [InlineData(SearchPurchasedProductsQuery.MaxPageSize, SearchPurchasedProductsQuery.MaxPageSize)]
    [InlineData(100000, SearchPurchasedProductsQuery.MaxPageSize)]
    [InlineData(-1, 0)]
    public void Map_PageSizeIsCapped(int? first, int expectedTake)
    {
        var contextMock = new Mock<IResolveConnectionContext>();
        contextMock.Setup(x => x.First).Returns(first);
        contextMock.Setup(x => x.Arguments).Returns(new Dictionary<string, ArgumentValue>());
        contextMock.Setup(x => x.UserContext).Returns(new GraphQLUserContext(new ClaimsPrincipal()));

        var query = new SearchCustomerPurchasedProductsQuery();
        query.Map(contextMock.Object);

        query.Take.Should().Be(expectedTake);
    }
}
