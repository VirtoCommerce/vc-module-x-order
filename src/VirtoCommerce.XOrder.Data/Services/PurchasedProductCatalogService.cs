using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediatR;
using Microsoft.Extensions.Caching.Memory;
using VirtoCommerce.MarketingModule.Core.Model.Promotions;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.Platform.Core.Common;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.Xapi.Core.Pipelines;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Services;
using static VirtoCommerce.XCatalog.Core.ModuleConstants;
using Price = VirtoCommerce.PricingModule.Core.Model.Price;
using PriceEvaluationContext = VirtoCommerce.PricingModule.Core.Model.PriceEvaluationContext;
using PricelistAssignment = VirtoCommerce.PricingModule.Core.Model.PricelistAssignment;

namespace VirtoCommerce.XOrder.Data.Services;

public class PurchasedProductCatalogService : IPurchasedProductCatalogService
{
    private const int DefaultProductBatchSize = 100;
    private const int DefaultCatalogCacheExpirationMinutes = 1;

    private static readonly string[] _requiredProductIncludeFields = ["__object", "price", "availabilityData.isActive"];

    private readonly IMediator _mediator;
    private readonly IPlatformMemoryCache _platformMemoryCache;
    private readonly IStoreService _storeService;
    private readonly IPricingEvaluatorService _pricingEvaluatorService;
    private readonly IGenericPipelineLauncher _pipeline;

    public PurchasedProductCatalogService(
        IMediator mediator,
        IPlatformMemoryCache platformMemoryCache,
        IStoreService storeService,
        IPricingEvaluatorService pricingEvaluatorService,
        IGenericPipelineLauncher pipeline)
    {
        _mediator = mediator;
        _platformMemoryCache = platformMemoryCache;
        _storeService = storeService;
        _pricingEvaluatorService = pricingEvaluatorService;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Fields for the stock and the brand; an override cannot drop the fields the price and the active flag need.
    /// </summary>
    protected virtual IList<string> ProductIncludeFields => ["availabilityData", "properties"];

    protected virtual int ProductBatchSize => DefaultProductBatchSize;

    /// <summary>
    /// Price changes expire the data sooner, so this bounds how old the stock and the brand can be.
    /// </summary>
    protected virtual TimeSpan CatalogCacheExpiration => TimeSpan.FromMinutes(DefaultCatalogCacheExpirationMinutes);

    public virtual async Task<IList<PurchasedProductCatalogInfo>> GetCatalogInfosAsync(PurchasedProductCatalogContext context, IList<string> productIds, CancellationToken cancellationToken)
    {
        if (productIds.IsNullOrEmpty())
        {
            return [];
        }

        var sortedProductIds = productIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var cacheKey = GetCatalogInfosCacheKey(context, sortedProductIds);

        return await _platformMemoryCache.GetOrCreateExclusiveAsync(cacheKey, async options =>
        {
            ConfigureCatalogInfosCache(options);

            return await LoadCatalogInfosNoCacheAsync(context, sortedProductIds, cancellationToken);
        });
    }

    /// <summary>
    /// Hashes the catalog query that loads all the products, so the key covers every input of the load.
    /// </summary>
    protected virtual string GetCatalogInfosCacheKey(PurchasedProductCatalogContext context, IList<string> productIds)
    {
        return CacheKey.With(GetType(), nameof(GetCatalogInfosAsync), CreateLoadProductsQuery(context, productIds).GetJsonSha256Hex());
    }

    protected virtual void ConfigureCatalogInfosCache(MemoryCacheEntryOptions options)
    {
        options.AddExpirationToken(GenericCachingRegion<Price>.CreateChangeToken());
        options.AddExpirationToken(GenericCachingRegion<PricelistAssignment>.CreateChangeToken());
        options.AddExpirationToken(GenericSearchCachingRegion<Promotion>.CreateChangeToken());
        options.AbsoluteExpirationRelativeToNow = ShorterOf(options.AbsoluteExpirationRelativeToNow, CatalogCacheExpiration);
        options.SlidingExpiration = null;
    }

    protected virtual async Task<IList<PurchasedProductCatalogInfo>> LoadCatalogInfosNoCacheAsync(PurchasedProductCatalogContext context, IList<string> productIds, CancellationToken cancellationToken)
    {
        var result = new List<PurchasedProductCatalogInfo>();
        var priceEvaluationContext = await CreatePriceEvaluationContextAsync(context);

        foreach (var batch in productIds.Chunk(ProductBatchSize))
        {
            var response = await _mediator.Send(CreateLoadProductsQuery(context, batch), cancellationToken);

            // Loading by id, unlike a catalog search, also returns inactive products, which are no longer sold.
            var catalogInfos = (response.Products ?? []).Where(x => x.IndexedProduct?.IsActive == true).Select(CreateCatalogInfo).ToList();
            await SetIsConfigurableAsync(catalogInfos, cancellationToken);
            await SetPricesAsync(priceEvaluationContext, catalogInfos);

            result.AddRange(catalogInfos);
        }

        return result;
    }

    protected virtual async Task SetIsConfigurableAsync(IList<PurchasedProductCatalogInfo> catalogInfos, CancellationToken cancellationToken)
    {
        if (catalogInfos.Count == 0)
        {
            return;
        }

        var query = AbstractTypeFactory<GetProductConfigurationsQuery>.TryCreateInstance();
        query.ProductIds = catalogInfos.Select(x => x.ProductId).ToArray();

        var isConfigurable = await _mediator.Send(query, cancellationToken);

        foreach (var catalogInfo in catalogInfos)
        {
            catalogInfo.IsConfigurable = isConfigurable.GetValueOrDefault(catalogInfo.ProductId);
        }
    }

    protected virtual async Task SetPricesAsync(PriceEvaluationContext priceEvaluationContext, IList<PurchasedProductCatalogInfo> catalogInfos)
    {
        if (catalogInfos.Count == 0)
        {
            return;
        }

        priceEvaluationContext.ProductIds = catalogInfos.Select(x => x.ProductId).ToArray();

        var prices = (await _pricingEvaluatorService.EvaluateProductPricesAsync(priceEvaluationContext)).ToLookup(x => x.ProductId);

        foreach (var catalogInfo in catalogInfos)
        {
            catalogInfo.Prices = prices[catalogInfo.ProductId].OrderBy(x => x.MinQuantity).ThenBy(x => x.List).ToList();
        }
    }

    protected virtual async Task<PriceEvaluationContext> CreatePriceEvaluationContextAsync(PurchasedProductCatalogContext context)
    {
        var store = await _storeService.GetNoCloneAsync(context.StoreId, StoreResponseGroup.StoreInfo.ToString());

        var priceEvaluationContext = AbstractTypeFactory<PriceEvaluationContext>.TryCreateInstance();
        priceEvaluationContext.Currency = context.CurrencyCode;
        priceEvaluationContext.StoreId = context.StoreId;
        priceEvaluationContext.CatalogId = store?.Catalog;
        priceEvaluationContext.CustomerId = context.UserId;
        priceEvaluationContext.OrganizationId = context.OrganizationId;
        priceEvaluationContext.Language = context.CultureName;
        priceEvaluationContext.CertainDate = DateTime.UtcNow;

        await _pipeline.Execute(priceEvaluationContext);

        return priceEvaluationContext;
    }

    protected virtual LoadProductsQuery CreateLoadProductsQuery(PurchasedProductCatalogContext context, IList<string> productIds)
    {
        var query = AbstractTypeFactory<LoadProductsQuery>.TryCreateInstance();
        query.ObjectIds = productIds;
        query.StoreId = context.StoreId;
        query.UserId = context.UserId;
        query.OrganizationId = context.OrganizationId;
        query.CurrencyCode = context.CurrencyCode;
        query.CultureName = context.CultureName;
        query.IncludeFields = _requiredProductIncludeFields.Union(ProductIncludeFields).ToList();

        return query;
    }

    protected virtual PurchasedProductCatalogInfo CreateCatalogInfo(ExpProduct expProduct)
    {
        var catalogInfo = AbstractTypeFactory<PurchasedProductCatalogInfo>.TryCreateInstance();
        catalogInfo.ProductId = expProduct.Id;
        catalogInfo.BrandName = GetBrandName(expProduct);
        catalogInfo.AvailableQuantity = expProduct.IndexedProduct?.TrackInventory == true ? expProduct.AvailableQuantity : null;
        catalogInfo.Price = GetCurrentPrice(expProduct);

        return catalogInfo;
    }

    protected virtual string GetBrandName(ExpProduct expProduct)
    {
        return expProduct.IndexedProduct?.Properties
            ?.FirstOrDefault(x => x.Name.EqualsIgnoreCase(DefaultBrandPropertyName))
            ?.Values
            ?.FirstOrDefault(x => x.Value != null)
            ?.Value
            ?.ToString();
    }

    protected virtual ProductPrice GetCurrentPrice(ExpProduct expProduct)
    {
        return expProduct.AllPrices?.FirstOrDefault();
    }

    // The platform default may be shorter, e.g. when caching is disabled platform-wide.
    private static TimeSpan ShorterOf(TimeSpan? configured, TimeSpan expiration)
    {
        return configured.HasValue && configured.Value < expiration ? configured.Value : expiration;
    }
}
