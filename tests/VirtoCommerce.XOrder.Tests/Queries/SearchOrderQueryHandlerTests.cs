using System.Collections.Generic;
using System.Linq;
using System.Threading;
using FluentAssertions;
using Moq;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model.Search;
using VirtoCommerce.OrdersModule.Core.Search.Indexed;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.Xapi.Core.Models.Facets;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Services;
using VirtoCommerce.XOrder.Data.Queries;
using Xunit;

namespace VirtoCommerce.XOrder.Tests.Queries;

public class SearchOrderQueryHandlerTests
{
    private readonly Mock<ISearchPhraseParser> _searchPhraseParserMock = new();
    private readonly Mock<ICustomerOrderAggregateRepository> _aggregateRepositoryMock = new();
    private readonly Mock<IIndexedCustomerOrderSearchService> _searchServiceMock = new();
    private readonly Mock<IXOrderMapper> _mapperMock = new();

    private SearchOrderQueryHandler CreateHandler()
    {
        return new SearchOrderQueryHandler(
            _searchPhraseParserMock.Object,
            _aggregateRepositoryMock.Object,
            _searchServiceMock.Object,
            _mapperMock.Object);
    }

    [Fact]
    public async System.Threading.Tasks.Task Handle_MultipleAggregations_BuildsFacetMappingContextOnce()
    {
        // Every aggregation in one response must share the same context instance.
        var aggregations = new List<OrderAggregation>
        {
            new() { AggregationType = "attr", Field = "status" },
            new() { AggregationType = "attr", Field = "paymentMethod" },
        };

        _searchServiceMock
            .Setup(x => x.SearchCustomerOrdersAsync(It.IsAny<CustomerOrderIndexedSearchCriteria>()))
            .ReturnsAsync(new CustomerOrderIndexedSearchResult
            {
                TotalCount = 0,
                Results = [],
                Aggregations = aggregations,
            });

        _aggregateRepositoryMock
            .Setup(x => x.GetAggregatesFromOrdersAsync(It.IsAny<IList<CustomerOrder>>(), It.IsAny<string>()))
            .ReturnsAsync([]);

        var capturedContexts = new List<FacetMappingContext>();
        _mapperMock
            .Setup(x => x.ToFacetResult(It.IsAny<OrderAggregation>(), It.IsAny<FacetMappingContext>()))
            .Returns<OrderAggregation, FacetMappingContext>((_, context) =>
            {
                capturedContexts.Add(context);
                return null;
            });

        var handler = CreateHandler();
        var query = new SearchCustomerOrderQuery { CultureName = "en-US" };

        await handler.Handle(query, CancellationToken.None);

        capturedContexts.Should().HaveCount(2);
        capturedContexts[0].Should().BeSameAs(capturedContexts[1]);
        capturedContexts[0].Should().BeOfType<OrderFacetMappingContext>();
        capturedContexts[0].CultureName.Should().Be("en-US");
    }

    [Fact]
    public async System.Threading.Tasks.Task Handle_MultipleAggregations_AssignsOrderByPosition()
    {
        var aggregations = new List<OrderAggregation>
        {
            new() { AggregationType = "attr", Field = "status" },
            new() { AggregationType = "attr", Field = "paymentMethod" },
        };

        _searchServiceMock
            .Setup(x => x.SearchCustomerOrdersAsync(It.IsAny<CustomerOrderIndexedSearchCriteria>()))
            .ReturnsAsync(new CustomerOrderIndexedSearchResult
            {
                TotalCount = 0,
                Results = [],
                Aggregations = aggregations,
            });

        _aggregateRepositoryMock
            .Setup(x => x.GetAggregatesFromOrdersAsync(It.IsAny<IList<CustomerOrder>>(), It.IsAny<string>()))
            .ReturnsAsync([]);

        _mapperMock
            .Setup(x => x.ToFacetResult(It.IsAny<OrderAggregation>(), It.IsAny<FacetMappingContext>()))
            .Returns<OrderAggregation, FacetMappingContext>((agg, _) => new TermFacetResult { Name = agg.Field });

        var handler = CreateHandler();
        var query = new SearchCustomerOrderQuery { CultureName = "en-US" };

        var response = await handler.Handle(query, CancellationToken.None);

        response.Facets.Should().HaveCount(2);
        response.Facets[0].Order.Should().Be(0);
        response.Facets[1].Order.Should().Be(1);
    }

    [Fact]
    public async System.Threading.Tasks.Task Handle_NoAggregations_ReturnsEmptyFacets()
    {
        _searchServiceMock
            .Setup(x => x.SearchCustomerOrdersAsync(It.IsAny<CustomerOrderIndexedSearchCriteria>()))
            .ReturnsAsync(new CustomerOrderIndexedSearchResult
            {
                TotalCount = 0,
                Results = [],
                Aggregations = null,
            });

        _aggregateRepositoryMock
            .Setup(x => x.GetAggregatesFromOrdersAsync(It.IsAny<IList<CustomerOrder>>(), It.IsAny<string>()))
            .ReturnsAsync([]);

        var handler = CreateHandler();
        var query = new SearchCustomerOrderQuery { CultureName = "en-US" };

        var response = await handler.Handle(query, CancellationToken.None);

        response.Facets.Should().BeEmpty();
    }

    [Theory]
    [InlineData("cola crate", "cola crate", new[] { "line-1" })]
    [InlineData("COLA", "COLA", new[] { "line-1", "line-3" })]
    [InlineData("pep-330", "pep-330", new[] { "line-2" })]
    [InlineData("zero 24", "zero 24", new[] { "line-1" })]
    [InlineData("can", "can", new[] { "line-2", "line-4" })]
    [InlineData("sprite", "sprite", new string[0])]
    [InlineData("status:New \"zero crate\"", "zero crate", new[] { "line-1" })]
    public async System.Threading.Tasks.Task Handle_Keyword_ReturnsLinesWithEveryWordInNameOrSku(string filter, string keyword, string[] expectedLineItemIds)
    {
        _searchPhraseParserMock
            .Setup(x => x.Parse(filter))
            .Returns(new SearchPhraseParseResult { Keyword = keyword, Filters = [] });

        var aggregate = SetupOrder(
            new LineItem { Id = "line-1", Name = "Cola Zero crate", Sku = "COLA-24" },
            new LineItem { Id = "line-2", Name = "Pepsi can", Sku = "PEP-330" },
            new LineItem { Id = "line-3", Name = "Cola glass", Sku = null },
            new LineItem { Id = "line-4", Name = null, Sku = "CAN-6" });

        await CreateHandler().Handle(new SearchCustomerOrderQuery { Filter = filter }, CancellationToken.None);

        aggregate.MatchedLineItemIds.Should().Equal(expectedLineItemIds);
    }

    [Fact]
    public async System.Threading.Tasks.Task Handle_NoLineHasEveryWord_ReturnsLinesWithAnyWord()
    {
        _searchPhraseParserMock
            .Setup(x => x.Parse("cola crate"))
            .Returns(new SearchPhraseParseResult { Keyword = "cola crate", Filters = [] });

        var aggregate = SetupOrder(
            new LineItem { Id = "line-1", Name = "Cola Zero" },
            new LineItem { Id = "line-2", Name = "Wooden crate" },
            new LineItem { Id = "line-3", Name = "Pepsi can" });

        await CreateHandler().Handle(new SearchCustomerOrderQuery { Filter = "cola crate" }, CancellationToken.None);

        aggregate.MatchedLineItemIds.Should().Equal("line-1", "line-2");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("status:New")]
    public async System.Threading.Tasks.Task Handle_NoKeyword_ReturnsNoMatchedLines(string filter)
    {
        _searchPhraseParserMock
            .Setup(x => x.Parse(It.IsAny<string>()))
            .Returns(new SearchPhraseParseResult { Keyword = string.Empty, Filters = [] });

        var aggregate = SetupOrder(new LineItem { Id = "line-1", Name = "status:New Cola", Sku = "COLA" });

        await CreateHandler().Handle(new SearchCustomerOrderQuery { Filter = filter }, CancellationToken.None);

        aggregate.MatchedLineItemIds.Should().BeEmpty();
    }

    [Fact]
    public async System.Threading.Tasks.Task Handle_SeveralOrders_ReturnsMatchedLinesOfEachOrder()
    {
        _searchPhraseParserMock
            .Setup(x => x.Parse("cola crate"))
            .Returns(new SearchPhraseParseResult { Keyword = "cola crate", Filters = [] });

        var aggregates = SetupOrders(
            new CustomerOrder { Id = "order-1", Items = [new LineItem { Id = "line-1", Name = "Cola Zero crate" }, new LineItem { Id = "line-2", Name = "Cola glass" }] },
            new CustomerOrder { Id = "order-2", Items = [new LineItem { Id = "line-3", Name = "Cola Zero" }, new LineItem { Id = "line-4", Name = "Wooden crate" }, new LineItem { Id = "line-5", Name = "Pepsi can" }] });

        await CreateHandler().Handle(new SearchCustomerOrderQuery { Filter = "cola crate" }, CancellationToken.None);

        aggregates[0].MatchedLineItemIds.Should().Equal("line-1");
        aggregates[1].MatchedLineItemIds.Should().Equal("line-3", "line-4");
    }

    private CustomerOrderAggregate SetupOrder(params LineItem[] items)
    {
        return SetupOrders(new CustomerOrder { Id = "order-1", Items = items })[0];
    }

    private IList<CustomerOrderAggregate> SetupOrders(params CustomerOrder[] orders)
    {
        var aggregates = orders
            .Select(x => new CustomerOrderAggregate(null, null).GrabCustomerOrder(x, null, null, null))
            .ToList();

        _searchServiceMock
            .Setup(x => x.SearchCustomerOrdersAsync(It.IsAny<CustomerOrderIndexedSearchCriteria>()))
            .ReturnsAsync(new CustomerOrderIndexedSearchResult { TotalCount = orders.Length, Results = orders });

        _aggregateRepositoryMock
            .Setup(x => x.GetAggregatesFromOrdersAsync(It.IsAny<IList<CustomerOrder>>(), It.IsAny<string>()))
            .ReturnsAsync(aggregates);

        return aggregates;
    }
}
