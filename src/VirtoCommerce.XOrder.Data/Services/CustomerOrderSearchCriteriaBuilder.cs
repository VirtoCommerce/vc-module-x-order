using System;
using System.Collections.Generic;
using System.Linq;
using GraphQL;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Model.Search;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.SearchModule.Core.Model;
using VirtoCommerce.SearchModule.Core.Services;
using VirtoCommerce.Xapi.Core.Helpers;

namespace VirtoCommerce.XOrder.Data.Services
{
    public class CustomerOrderSearchCriteriaBuilder
    {
        /// <summary>
        /// Index fields that hold the caller's scope (see <see cref="WithCustomerId"/> and <see cref="WithOrganizationId"/>).
        /// </summary>
        protected static readonly IReadOnlyList<string> ScopeFieldNames = Array.AsReadOnly(["customerid", "organizationid"]);

        private readonly ISearchPhraseParser _phraseParser;
        private readonly CustomerOrderIndexedSearchCriteria _searchCriteria;

        public CustomerOrderSearchCriteriaBuilder(ISearchPhraseParser phraseParser) : this()
        {
            _phraseParser = phraseParser;
        }

        public CustomerOrderSearchCriteriaBuilder()
        {
            _searchCriteria = AbstractTypeFactory<CustomerOrderIndexedSearchCriteria>.TryCreateInstance();
        }

        public virtual CustomerOrderIndexedSearchCriteria Build()
        {
            return _searchCriteria.Clone() as CustomerOrderIndexedSearchCriteria;
        }

        public CustomerOrderSearchCriteriaBuilder ParseFilters(string filterPhrase)
        {
            if (filterPhrase == null)
            {
                return this;
            }

            if (_phraseParser == null)
            {
                throw new OperationCanceledException("phrase parser must be set");
            }

            _searchCriteria.Keyword = filterPhrase;

            return this;
        }

        public CustomerOrderSearchCriteriaBuilder ParseFacets(string facetPhrase)
        {
            if (facetPhrase == null)
            {
                return this;
            }

            if (_phraseParser == null)
            {
                throw new OperationCanceledException("phrase parser must be set");
            }

            var restrictedField = GetFacetFieldNames(facetPhrase).FirstOrDefault(x => !IsFacetFieldAllowed(x));
            if (restrictedField != null)
            {
                throw new ExecutionError($"Facet by the '{restrictedField}' field is not allowed.") { Code = Constants.ValidationErrorCode };
            }

            _searchCriteria.Facet = facetPhrase;

            return this;
        }

        /// <summary>
        /// False for fields whose facet would remove the caller's scope filter: the order search drops every filter
        /// whose field name is a prefix of the facet field name.
        /// </summary>
        protected virtual bool IsFacetFieldAllowed(string fieldName)
        {
            return !ScopeFieldNames.Any(x => fieldName.StartsWith(x, StringComparison.OrdinalIgnoreCase));
        }

        private IEnumerable<string> GetFacetFieldNames(string facetPhrase)
        {
            var parseResult = _phraseParser.Parse(facetPhrase);

            var filterFieldNames = parseResult?.Filters?.OfType<INamedFilter>().Select(x => x.FieldName) ?? [];
            var termFieldNames = parseResult?.Keyword?.Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? [];

            return filterFieldNames.Concat(termFieldNames).Where(x => !string.IsNullOrEmpty(x));
        }

        public CustomerOrderSearchCriteriaBuilder WithCustomerId(string customerId)
        {
            if (!string.IsNullOrEmpty(customerId))
            {
                // Scope must be a filter field, not part of the user-controlled Keyword: the phrase grammar's OR would
                // otherwise let a crafted keyword (e.g. 'OR status:"..."') escape it and read other customers' orders.
                _searchCriteria.CustomerId = customerId;
            }

            return this;
        }

        public CustomerOrderSearchCriteriaBuilder WithOrganizationId(string organizationId)
        {
            if (!string.IsNullOrEmpty(organizationId))
            {
                // Scope goes to a field, never the parsed Keyword (see WithCustomerId).
                _searchCriteria.OrganizationId = organizationId;
            }

            return this;
        }

        public CustomerOrderSearchCriteriaBuilder WithPaging(int skip, int take)
        {
            _searchCriteria.Skip = skip;
            _searchCriteria.Take = take;
            return this;
        }

        public CustomerOrderSearchCriteriaBuilder WithSorting(string sort)
        {
            _searchCriteria.Sort = sort ?? _searchCriteria.Sort;

            return this;
        }

        public CustomerOrderSearchCriteriaBuilder AddResponseGroup(CustomerOrderResponseGroup responseGroup)
        {
            _searchCriteria.ResponseGroup = responseGroup.ToString();

            return this;
        }

        public CustomerOrderSearchCriteriaBuilder WithCultureName(string cultureName)
        {
            _searchCriteria.LanguageCode = cultureName;
            return this;
        }
    }
}
