using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Services;

public interface IPurchasedProductCatalogService
{
    /// <summary>
    /// Returns only products that are still sold. The result is cached and shared with later requests, so it must not be changed.
    /// </summary>
    Task<IList<PurchasedProductCatalogInfo>> GetCatalogInfosAsync(PurchasedProductCatalogContext context, IList<string> productIds, CancellationToken cancellationToken);
}
