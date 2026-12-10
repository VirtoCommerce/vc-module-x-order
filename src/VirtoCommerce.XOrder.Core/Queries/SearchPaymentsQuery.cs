using System;
using GraphQL;
using GraphQL.Builders;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.OrdersModule.Core.Model.Search;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Infrastructure;
using static VirtoCommerce.Xapi.Core.ModuleConstants;

namespace VirtoCommerce.XOrder.Core.Queries
{
    public class SearchPaymentsQuery : IQuery<PaymentSearchResult>, IExtendableQuery
    {
        /// <summary>
        /// The largest page a caller can request.
        /// </summary>
        public const int MaxPageSize = 100;

        public string Sort { get; set; }
        public int Skip { get; set; }
        public int Take { get; set; }
        public string Filter { get; set; }
        public string CultureName { get; set; }
        public string CustomerId { get; set; }

        public virtual void Map(IResolveFieldContext context)
        {
            var connectionContext = (IResolveConnectionContext)context;
            Skip = Convert.ToInt32(connectionContext.After ?? 0.ToString());
            Take = Math.Clamp(connectionContext.First ?? connectionContext.PageSize ?? Connections.DefaultPageSize, 0, MaxPageSize);
            CultureName = connectionContext.GetArgument<string>(nameof(Currency.CultureName).ToCamelCase());
            Filter = connectionContext.GetArgument<string>("filter");
            Sort = connectionContext.GetArgument<string>("sort");
            CustomerId = connectionContext.GetArgumentOrValue<string>("userId");
        }
    }
}
