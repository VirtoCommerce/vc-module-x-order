using System.Collections.Generic;
using System.Threading.Tasks;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Services;

public interface IPurchasedProductLineService
{
    /// <summary>
    /// Returns the product line items of every order in the criteria's scope, cancelled ones included.
    /// </summary>
    Task<IList<PurchasedProductLine>> GetLinesAsync(PurchasedProductCriteria criteria);
}
