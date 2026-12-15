using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Data.Model;
using VirtoCommerce.OrdersModule.Data.Repositories;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Services;

namespace VirtoCommerce.XOrder.Data.Services;

public class PurchasedProductLineService : IPurchasedProductLineService
{
    private readonly Func<IOrderRepository> _repositoryFactory;
    private readonly IPlatformMemoryCache _platformMemoryCache;

    public PurchasedProductLineService(Func<IOrderRepository> repositoryFactory, IPlatformMemoryCache platformMemoryCache)
    {
        _repositoryFactory = repositoryFactory;
        _platformMemoryCache = platformMemoryCache;
    }

    public virtual async Task<IList<PurchasedProductLine>> GetLinesAsync(PurchasedProductCriteria criteria)
    {
        EnsureScope(criteria);

        var cacheKey = CacheKey.With(GetType(), nameof(GetLinesAsync), criteria.GetCacheKey());

        return await _platformMemoryCache.GetOrCreateExclusiveAsync(cacheKey, async options =>
        {
            // Attached before the load, so an order saved while it runs expires the entry instead of being missed.
            options.AddExpirationToken(CreateChangeToken(criteria));

            return await LoadLinesAsync(criteria);
        });
    }

    protected virtual void EnsureScope(PurchasedProductCriteria criteria)
    {
        ArgumentNullException.ThrowIfNull(criteria);

        if (string.IsNullOrEmpty(criteria.StoreId))
        {
            throw new ArgumentException("StoreId is required.", nameof(criteria));
        }

        if (string.IsNullOrEmpty(criteria.CustomerId) && string.IsNullOrEmpty(criteria.OrganizationId))
        {
            throw new ArgumentException("CustomerId or OrganizationId is required: purchased products are read for one buyer's scope.", nameof(criteria));
        }
    }

    protected virtual IChangeToken CreateChangeToken(PurchasedProductCriteria criteria)
    {
        // Expired by the order services on every save or delete of an order, line items and statuses included.
        return GenericSearchCachingRegion<CustomerOrder>.CreateChangeToken();
    }

    protected virtual async Task<IList<PurchasedProductLine>> LoadLinesAsync(PurchasedProductCriteria criteria)
    {
        using var repository = _repositoryFactory();

        // One projection of the scope's line items: no order graph is loaded, so the cost grows with the number of lines only.
        // A plain join rather than SelectMany over order.Items, which EF translates to APPLY/LATERAL that not every provider supports.
        return await BuildQuery(repository, criteria)
            .Join(
                repository.LineItems.Where(item => !item.IsGift && item.ProductId != null),
                order => order.Id,
                item => item.CustomerOrderId,
                (order, item) => new PurchasedProductLine
                {
                    OrderId = order.Id,
                    OrderNumber = order.Number,
                    OrderDate = order.CreatedDate,
                    Status = order.Status,
                    IsCancelled = order.IsCancelled || item.IsCancelled,
                    ProductId = item.ProductId,
                    Name = item.Name,
                    Sku = item.Sku,
                    ImageUrl = item.ImageUrl,
                    CatalogId = item.CatalogId,
                    CategoryId = item.CategoryId,
                    Quantity = item.Quantity,
                    PlacedPrice = item.Price - item.DiscountAmount,
                    PlacedPriceWithTax = item.PriceWithTax - item.DiscountAmountWithTax,
                    IsDiscountAmountRounded = item.IsDiscountAmountRounded,
                    Currency = item.Currency ?? order.Currency,
                })
            .ToListAsync();
    }

    protected virtual IQueryable<CustomerOrderEntity> BuildQuery(IOrderRepository repository, PurchasedProductCriteria criteria)
    {
        var query = repository.CustomerOrders.Where(x => !x.IsPrototype && x.StoreId == criteria.StoreId);

        if (!string.IsNullOrEmpty(criteria.CustomerId))
        {
            query = query.Where(x => x.CustomerId == criteria.CustomerId);
        }

        if (!string.IsNullOrEmpty(criteria.OrganizationId))
        {
            query = query.Where(x => x.OrganizationId == criteria.OrganizationId);
        }

        return query;
    }
}
