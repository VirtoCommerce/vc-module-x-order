using System;
using System.Collections.Generic;
using GraphQL;
using GraphQL.Types;
using VirtoCommerce.Xapi.Core.BaseQueries;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Index;

namespace VirtoCommerce.XOrder.Core.Queries;

public class SearchPurchasedProductsQuery : SearchQuery<SearchPurchasedProductsResponse>, IHasIncludeFields
{
    /// <summary>
    /// The largest page a caller can request.
    /// </summary>
    public const int MaxPageSize = 100;

    public string StoreId { get; set; }
    public string UserId { get; set; }
    public string OrganizationId { get; set; }
    public string CurrencyCode { get; set; }
    public string CultureName { get; set; }
    public string QuickFilter { get; set; }
    public IList<string> ProductIds { get; set; } = [];
    public IList<string> OrderStatuses { get; set; } = [];
    public IList<string> IncludeFields { get; set; } = [];

    public override IEnumerable<QueryArgument> GetArguments()
    {
        yield return Argument<NonNullGraphType<StringGraphType>>(nameof(StoreId), "Store Id");
        yield return Argument<StringGraphType>(nameof(CurrencyCode), "Currency of the current prices (\"USD\")");
        yield return Argument<StringGraphType>(nameof(CultureName), "Culture name (\"en-US\")");
        yield return Argument<StringGraphType>(nameof(Keyword), "Words to find in the product name, SKU or brand");
        yield return Argument<StringGraphType>(nameof(Sort), "The sort expression: lastOrderedDate, quantity, ordersCount, name or price, with :asc or :desc (\"lastOrderedDate:desc\")");
        yield return Argument<StringGraphType>(nameof(QuickFilter), "Quick filter: all, reorderDue, priceChanged or lowStock");
        yield return Argument<ListGraphType<NonNullGraphType<StringGraphType>>>(nameof(OrderStatuses), "Only products bought in orders with any of these statuses (\"New\", \"Completed\")");
        yield return Argument<ListGraphType<NonNullGraphType<StringGraphType>>>(nameof(ProductIds), "Only these products, for example to read the history of one");
    }

    public override void Map(IResolveFieldContext context)
    {
        base.Map(context);

        Take = Math.Clamp(Take, 0, MaxPageSize);
        StoreId = context.GetArgument<string>(nameof(StoreId));
        CurrencyCode = context.GetArgument<string>(nameof(CurrencyCode));
        CultureName = context.GetArgument<string>(nameof(CultureName));
        QuickFilter = context.GetArgument<string>(nameof(QuickFilter));
        ProductIds = context.GetArgument<List<string>>(nameof(ProductIds)) ?? [];
        OrderStatuses = context.GetArgument<List<string>>(nameof(OrderStatuses)) ?? [];
        UserId = context.GetCurrentUserId();
        OrganizationId = context.GetCurrentOrganizationId();
    }
}
