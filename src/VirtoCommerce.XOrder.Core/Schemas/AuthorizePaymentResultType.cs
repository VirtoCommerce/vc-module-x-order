using System.Linq;
using GraphQL;
using GraphQL.Types;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.Xapi.Core.Schemas;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Schemas
{
    public class AuthorizePaymentResultType : ObjectGraphType<AuthorizePaymentResult>
    {
        public AuthorizePaymentResultType()
        {
            Field(x => x.IsSuccess);
            Field(x => x.ErrorMessage, nullable: true);
            Field(x => x.RequiresAction).Description("True when the customer must confirm the payment with the bank (3-D Secure) before it completes.");
            Field(x => x.ActionRedirectUrl, nullable: true).Description("Where the customer confirms the payment, when the provider confirms it on its own page.");
            Field<ListGraphType<KeyValueType>>(nameof(AuthorizePaymentResult.PublicParameters).ToCamelCase())
                .Description("What the storefront needs to show the provider's confirmation step in the page.")
                .Resolve(context => context.Source.PublicParameters?.Select(x => new KeyValue { Key = x.Key, Value = x.Value }));
        }
    }
}
