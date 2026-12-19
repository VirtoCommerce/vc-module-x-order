using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model.Search;
using VirtoCommerce.OrdersModule.Core.Search.Indexed;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.Xapi.Core.Infrastructure;
using VirtoCommerce.XOrder.Core;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Core.Services;
using VirtoCommerce.XOrder.Data.Services;

namespace VirtoCommerce.XOrder.Data.Queries
{
    public class SearchOrderQueryHandler : IQueryHandler<SearchCustomerOrderQuery, SearchOrderResponse>, IQueryHandler<SearchOrganizationOrderQuery, SearchOrderResponse>
    {
        private readonly ICustomerOrderAggregateRepository _customerOrderAggregateRepository;
        private readonly ISearchPhraseParser _searchPhraseParser;
        private readonly IIndexedCustomerOrderSearchService _customerOrderSearchService;
        private readonly IXOrderMapper _mapper;

        public SearchOrderQueryHandler(ISearchPhraseParser searchPhraseParser,
            ICustomerOrderAggregateRepository customerOrderAggregateRepository,
            IIndexedCustomerOrderSearchService customerOrderSearchService,
            IXOrderMapper mapper)
        {
            _searchPhraseParser = searchPhraseParser;
            _customerOrderAggregateRepository = customerOrderAggregateRepository;
            _customerOrderSearchService = customerOrderSearchService;
            _mapper = mapper;
        }

        public virtual async Task<SearchOrderResponse> Handle(SearchCustomerOrderQuery request, CancellationToken cancellationToken)
        {
            return await SearchOrderQueryHandle(request);
        }

        public virtual async Task<SearchOrderResponse> Handle(SearchOrganizationOrderQuery request, CancellationToken cancellationToken)
        {
            return await SearchOrderQueryHandle(request);
        }

        protected virtual async Task<SearchOrderResponse> SearchOrderQueryHandle(SearchOrderQuery request)
        {
            var searchCriteria = GetOrderIndexedSearchCriteria(request);

            var searchResult = await _customerOrderSearchService.SearchCustomerOrdersAsync(searchCriteria);
            var aggregates = await _customerOrderAggregateRepository.GetAggregatesFromOrdersAsync(searchResult.Results, request.CultureName);
            SetMatchedLineItems(aggregates, searchCriteria);

            var context = CreateFacetMappingContext(request);
            var facets = searchResult.Aggregations?.Select((x, i) =>
            {
                var result = _mapper.ToFacetResult(x, context);
                result?.Order = i;

                return result;
            }).ToList() ?? [];

            return new SearchOrderResponse
            {
                TotalCount = searchResult.TotalCount,
                Results = aggregates,
                Facets = facets,
            };
        }

        protected virtual IList<string> GetKeywordWords(CustomerOrderIndexedSearchCriteria criteria)
        {
            if (string.IsNullOrWhiteSpace(criteria.Keyword))
            {
                return [];
            }

            var keyword = _searchPhraseParser.Parse(criteria.Keyword)?.Keyword;

            return keyword?
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList() ?? [];
        }

        protected virtual void SetMatchedLineItems(IList<CustomerOrderAggregate> aggregates, CustomerOrderIndexedSearchCriteria criteria)
        {
            var keywordWords = GetKeywordWords(criteria);

            if (keywordWords.Count == 0)
            {
                return;
            }

            foreach (var aggregate in aggregates)
            {
                var lineItems = aggregate.Order.Items ?? [];
                var matchedLineItems = lineItems.Where(x => keywordWords.All(word => IsLineItemMatched(x, word, criteria))).ToList();

                // The index also finds an order whose words are spread over several lines
                if (matchedLineItems.Count == 0)
                {
                    matchedLineItems = lineItems.Where(x => keywordWords.Any(word => IsLineItemMatched(x, word, criteria))).ToList();
                }

                aggregate.MatchedLineItemIds = matchedLineItems.Select(x => x.Id).ToList();
            }
        }

        protected virtual bool IsLineItemMatched(LineItem lineItem, string keywordWord, CustomerOrderIndexedSearchCriteria criteria)
        {
            return lineItem.Name?.Contains(keywordWord, StringComparison.OrdinalIgnoreCase) == true ||
                lineItem.Sku?.Contains(keywordWord, StringComparison.OrdinalIgnoreCase) == true;
        }

        protected virtual OrderFacetMappingContext CreateFacetMappingContext(SearchOrderQuery request)
        {
            var context = AbstractTypeFactory<OrderFacetMappingContext>.TryCreateInstance();
            context.CultureName = request.CultureName;

            return context;
        }

        protected virtual CustomerOrderIndexedSearchCriteria GetOrderIndexedSearchCriteria(SearchOrderQuery request)
        {
            var searchCriteriaBuilder = GetIndexedSearchRequestBuilder(request);
            return searchCriteriaBuilder.Build();
        }

        protected virtual CustomerOrderSearchCriteriaBuilder GetIndexedSearchRequestBuilder(SearchOrderQuery request)
        {
            var searchCriteriaBuilder = new CustomerOrderSearchCriteriaBuilder(_searchPhraseParser)
                                        .WithCultureName(request.CultureName)
                                        .ParseFilters(request.Filter)
                                        .ParseFacets(request.Facet)
                                        .WithPaging(request.Skip, request.Take)
                                        .WithSorting(request.Sort);

            switch (request)
            {
                case SearchCustomerOrderQuery customerOrderQuery:
                    searchCriteriaBuilder = searchCriteriaBuilder.WithCustomerId(customerOrderQuery.CustomerId);
                    searchCriteriaBuilder = searchCriteriaBuilder.WithOrganizationId(customerOrderQuery.OrganizationId);
                    break;
                case SearchOrganizationOrderQuery organizationOrderQuery:
                    searchCriteriaBuilder = searchCriteriaBuilder.WithOrganizationId(organizationOrderQuery.OrganizationId);
                    break;
            }

            return searchCriteriaBuilder;
        }
    }
}
