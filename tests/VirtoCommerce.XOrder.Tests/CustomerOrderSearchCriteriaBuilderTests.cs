using FluentAssertions;
using GraphQL;
using Moq;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.XOrder.Data.Services;
using Xunit;

namespace VirtoCommerce.XOrder.Tests;

public class CustomerOrderSearchCriteriaBuilderTests
{
    // The caller's scope (customer/organization) must land in criteria fields that are AND-ed as top-level filters,
    // never concatenated into the parsed Keyword. Otherwise a crafted user filter with an OR operator
    // (e.g. 'OR status:"Processing"') re-parses the scope terms as OR alternatives and returns other customers' orders.
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("status:\"Processing\"")]
    [InlineData("OR status:\"Processing\"")]
    [InlineData("OR")]
    public void Scope_IsHeldInCriteriaFields_NotInTheParsedKeyword(string userFilter)
    {
        var builder = new CustomerOrderSearchCriteriaBuilder(Mock.Of<ISearchPhraseParser>())
            .ParseFilters(userFilter)
            .WithCustomerId("the-buyer")
            .WithOrganizationId("the-org");

        var criteria = builder.Build();

        // Scope is carried as fields (CustomerOrderSearchRequestBuilder turns these into AND-ed term filters).
        criteria.CustomerId.Should().Be("the-buyer");
        criteria.OrganizationId.Should().Be("the-org");
        criteria.CustomerIds.Should().Contain("the-buyer");
        criteria.OrganizationIds.Should().Contain("the-org");

        // The user's text is the only thing in the parsed keyword, so no keyword can restructure the scope.
        criteria.Keyword.Should().Be(userFilter);
        if (!string.IsNullOrEmpty(userFilter))
        {
            criteria.Keyword.Should().NotContain("the-buyer").And.NotContain("the-org");
        }
    }

    // The order search drops every filter whose field name is a prefix of the facet field name, so a facet on a scope
    // field would aggregate over all customers' or organizations' orders.
    [Theory]
    [InlineData("customerid")]
    [InlineData("CustomerId")]
    [InlineData("customeridx")]
    [InlineData("status organizationid")]
    public void ParseFacets_ScopeFieldAsTermFacet_Rejected(string facet)
    {
        var builder = new CustomerOrderSearchCriteriaBuilder(ParserReturning(facet));

        var act = () => builder.ParseFacets(facet);

        act.Should().Throw<ExecutionError>();
        builder.Build().Facet.Should().BeNull();
    }

    [Fact]
    public void ParseFacets_ScopeFieldAsRangeFacet_Rejected()
    {
        var parser = ParserReturning(keyword: null, new RangeFilter { FieldName = "organizationid", Values = [] });

        var act = () => new CustomerOrderSearchCriteriaBuilder(parser).ParseFacets("organizationid:[a TO z]");

        act.Should().Throw<ExecutionError>();
    }

    [Theory]
    [InlineData("status")]
    [InlineData("status currency storeid")]
    [InlineData("customername")]
    public void ParseFacets_OtherFields_Allowed(string facet)
    {
        var criteria = new CustomerOrderSearchCriteriaBuilder(ParserReturning(facet))
            .ParseFacets(facet)
            .WithCustomerId("the-buyer")
            .Build();

        criteria.Facet.Should().Be(facet);
    }

    private static ISearchPhraseParser ParserReturning(string keyword, params IFilter[] filters)
    {
        var parserMock = new Mock<ISearchPhraseParser>();
        parserMock
            .Setup(x => x.Parse(It.IsAny<string>()))
            .Returns(new SearchPhraseParseResult { Keyword = keyword, Filters = [.. filters] });

        return parserMock.Object;
    }
}
