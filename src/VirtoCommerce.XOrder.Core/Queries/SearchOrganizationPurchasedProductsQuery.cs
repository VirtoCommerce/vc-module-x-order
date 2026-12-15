using System.Collections.Generic;
using GraphQL;
using GraphQL.Types;

namespace VirtoCommerce.XOrder.Core.Queries;

/// <summary>
/// Products from every order of an organization the signed-in user belongs to: the scope of the "organizationOrders" query.
/// </summary>
public class SearchOrganizationPurchasedProductsQuery : SearchPurchasedProductsQuery
{
    public override IEnumerable<QueryArgument> GetArguments()
    {
        foreach (var argument in base.GetArguments())
        {
            yield return argument;
        }

        yield return Argument<StringGraphType>(nameof(OrganizationId));
    }

    public override void Map(IResolveFieldContext context)
    {
        base.Map(context);

        OrganizationId = context.GetArgument<string>(nameof(OrganizationId));
    }
}
