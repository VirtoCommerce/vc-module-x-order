using System.Collections.Generic;
using GraphQL;
using GraphQL.Types;

namespace VirtoCommerce.XOrder.Core.Queries;

/// <summary>
/// The same scope as the organization's order list: every order of an organization the signed-in user belongs to.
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
