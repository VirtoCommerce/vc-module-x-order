using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Services;

public interface IPurchasedProductCatalogService
{
    /// <summary>
    /// What the catalog says now about the products that are still sold. The data is cached and shared with later requests, so it must not be changed.
    /// </summary>
    Task<IList<PurchasedProductCatalogInfo>> GetCatalogInfosAsync(PurchasedProductCatalogContext context, IList<string> productIds, CancellationToken cancellationToken);
}
