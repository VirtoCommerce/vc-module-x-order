using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using MediatR;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using VirtoCommerce.CatalogModule.Core.Model;
using VirtoCommerce.CoreModule.Core.Common;
using VirtoCommerce.CoreModule.Core.Currency;
using VirtoCommerce.InventoryModule.Core.Model;
using VirtoCommerce.MarketingModule.Core.Model.Promotions;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.PricingModule.Core.Services;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.Xapi.Core.Pipelines;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Data.Services;
using Xunit;
using Price = VirtoCommerce.PricingModule.Core.Model.Price;
using PriceEvaluationContext = VirtoCommerce.PricingModule.Core.Model.PriceEvaluationContext;
using PricelistAssignment = VirtoCommerce.PricingModule.Core.Model.PricelistAssignment;

namespace VirtoCommerce.XOrder.Tests.Services;

public class PurchasedProductCatalogServiceTests
{
    private static readonly Currency Usd = new(Language.InvariantLanguage, "USD") { RoundingPolicy = new DefaultMoneyRoundingPolicy() };

    private readonly Mock<IMediator> _mediatorMock = new();
    private readonly Mock<IStoreService> _storeServiceMock = new();
    private readonly Mock<IPricingEvaluatorService> _pricingEvaluatorServiceMock = new();
    private readonly Mock<IGenericPipelineLauncher> _pipelineMock = new();
    private readonly List<ExpProduct> _catalogProducts = [];
    private readonly HashSet<string> _configurableProductIds = [];
    private readonly List<Price> _prices = [];
    private PlatformMemoryCache _platformMemoryCache = CreatePlatformMemoryCache(cacheEnabled: true);

    public PurchasedProductCatalogServiceTests()
    {
        _mediatorMock
            .Setup(x => x.Send(It.IsAny<LoadProductsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LoadProductsQuery query, CancellationToken _) =>
                new LoadProductResponse(_catalogProducts.Where(x => query.ObjectIds.Contains(x.Id)).ToList()));

        _mediatorMock
            .Setup(x => x.Send(It.IsAny<GetProductConfigurationsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((GetProductConfigurationsQuery query, CancellationToken _) =>
                query.ProductIds.ToDictionary(x => x, _configurableProductIds.Contains));

        _storeServiceMock
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([new Store { Id = "store", Catalog = "catalog" }]);

        _pricingEvaluatorServiceMock
            .Setup(x => x.EvaluateProductPricesAsync(It.IsAny<PriceEvaluationContext>()))
            .ReturnsAsync((PriceEvaluationContext context) => _prices.Where(x => context.ProductIds.Contains(x.ProductId)).ToList());
    }

    [Fact]
    public async Task GetCatalogInfosAsync_MapsThePriceStockAndBrand()
    {
        AddCatalogProduct("p1", price: 10m, brand: "Acme");

        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        var catalogInfo = catalogInfos.Should().ContainSingle().Subject;
        catalogInfo.ProductId.Should().Be("p1");
        catalogInfo.Price.ActualPrice.Amount.Should().Be(10m);
        catalogInfo.BrandName.Should().Be("Acme");
        catalogInfo.AvailableQuantity.Should().Be(1000);
    }

    [Fact]
    public async Task GetCatalogInfosAsync_KeepsThePriceListRowsByMinimumQuantity()
    {
        AddCatalogProduct("p1", price: 10m);
        _prices.Add(new Price { ProductId = "p1", Currency = Usd.Code, MinQuantity = 100, List = 8m });
        _prices.Add(new Price { ProductId = "p1", Currency = Usd.Code, MinQuantity = 10, List = 9m });

        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        catalogInfos.Single().Prices.Select(x => (x.MinQuantity, x.List)).Should().Equal((1, 10m), (10, 9m), (100, 8m));
    }

    [Fact]
    public async Task GetCatalogInfosAsync_EvaluatesThePricesForTheStoreCatalogBuyerCurrencyAndCulture()
    {
        AddCatalogProduct("p1", price: 10m);
        var context = CreateContext();
        context.OrganizationId = "organization";
        context.CultureName = "de-DE";

        await GetCatalogInfosAsync(context, ["p1"]);

        _pipelineMock.Verify(x => x.Execute(It.IsAny<PriceEvaluationContext>()), Times.Once);
        _pricingEvaluatorServiceMock.Verify(x => x.EvaluateProductPricesAsync(It.Is<PriceEvaluationContext>(evaluationContext =>
            evaluationContext.StoreId == "store" &&
            evaluationContext.CatalogId == "catalog" &&
            evaluationContext.CustomerId == "user" &&
            evaluationContext.OrganizationId == "organization" &&
            evaluationContext.Currency == Usd.Code &&
            evaluationContext.Language == "de-DE" &&
            evaluationContext.ProductIds.SequenceEqual(new[] { "p1" }))), Times.Once);
    }

    [Fact]
    public async Task GetCatalogInfosAsync_MarksConfigurableProducts()
    {
        AddCatalogProduct("p1", price: 10m);
        AddCatalogProduct("p2", price: 10m);
        _configurableProductIds.Add("p2");

        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), ["p1", "p2"]);

        catalogInfos.Select(x => (x.ProductId, x.IsConfigurable)).Should().BeEquivalentTo([("p1", false), ("p2", true)]);
    }

    [Fact]
    public async Task GetCatalogInfosAsync_NoProducts_DoesNotLoadTheCatalog()
    {
        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), []);

        catalogInfos.Should().BeEmpty();
        VerifyCatalogLoads(Times.Never());
    }

    [Fact]
    public async Task GetCatalogInfosAsync_MoreProductsThanOneBatch_LoadsAllInBatches()
    {
        var productIds = Enumerable.Range(1, 150).Select(i => $"p{i}").ToList();
        productIds.ForEach(id => AddCatalogProduct(id, price: 10m));

        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), productIds);

        catalogInfos.Should().HaveCount(150).And.OnlyContain(x => x.Price != null);
        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task GetCatalogInfosAsync_SameProductsInAnotherOrder_ReusesTheCatalogData()
    {
        AddCatalogProduct("p1", price: 10m);
        AddCatalogProduct("p2", price: 20m);

        await GetCatalogInfosAsync(CreateContext(), ["p1", "p2"]);
        var catalogInfos = await GetCatalogInfosAsync(CreateContext(), ["p2", "p1"]);

        catalogInfos.Select(x => x.ProductId).Should().BeEquivalentTo("p1", "p2");
        VerifyCatalogLoads(Times.Once());
    }

    [Theory]
    [InlineData("another-store", null, null, null, null)]
    [InlineData(null, "another-user", null, null, null)]
    [InlineData(null, null, "another-organization", null, null)]
    [InlineData(null, null, null, "EUR", null)]
    [InlineData(null, null, null, null, "de-DE")]
    public async Task GetCatalogInfosAsync_AnotherStoreUserOrganizationCurrencyOrCulture_LoadsTheCatalogAgain(string storeId, string userId, string organizationId, string currencyCode, string cultureName)
    {
        AddCatalogProduct("p1", price: 10m);

        await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        var context = CreateContext();
        context.StoreId = storeId ?? context.StoreId;
        context.UserId = userId ?? context.UserId;
        context.OrganizationId = organizationId ?? context.OrganizationId;
        context.CurrencyCode = currencyCode ?? context.CurrencyCode;
        context.CultureName = cultureName ?? context.CultureName;
        await GetCatalogInfosAsync(context, ["p1"]);

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task GetCatalogInfosAsync_AnotherProductSet_LoadsTheCatalogAgain()
    {
        AddCatalogProduct("p1", price: 10m);
        AddCatalogProduct("p2", price: 20m);

        await GetCatalogInfosAsync(CreateContext(), ["p1"]);
        await GetCatalogInfosAsync(CreateContext(), ["p1", "p2"]);

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Theory]
    [InlineData(nameof(Price))]
    [InlineData(nameof(PricelistAssignment))]
    [InlineData(nameof(Promotion))]
    public async Task GetCatalogInfosAsync_PricesOrPromotionsChanged_LoadsTheCatalogAgain(string changed)
    {
        AddCatalogProduct("p1", price: 10m);

        await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        Action expireRegion = changed switch
        {
            nameof(Price) => GenericCachingRegion<Price>.ExpireRegion,
            nameof(PricelistAssignment) => GenericCachingRegion<PricelistAssignment>.ExpireRegion,
            _ => GenericSearchCachingRegion<Promotion>.ExpireRegion,
        };
        expireRegion();

        await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task GetCatalogInfosAsync_CachingDisabled_LoadsTheCatalogEveryTime()
    {
        _platformMemoryCache = CreatePlatformMemoryCache(cacheEnabled: false);
        AddCatalogProduct("p1", price: 10m);

        await GetCatalogInfosAsync(CreateContext(), ["p1"]);
        await GetCatalogInfosAsync(CreateContext(), ["p1"]);

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task GetCatalogInfosAsync_IncludeFieldsOverridden_StillLoadsTheIndexedProductThePriceAndTheActiveFlag()
    {
        AddCatalogProduct("p1", price: 10m);
        var service = new PropertiesOnlyCatalogService(_mediatorMock.Object, _platformMemoryCache, _storeServiceMock.Object,
            _pricingEvaluatorServiceMock.Object, _pipelineMock.Object);

        await service.GetCatalogInfosAsync(CreateContext(), ["p1"], CancellationToken.None);

        _mediatorMock.Verify(x => x.Send(
            It.Is<LoadProductsQuery>(query => query.IncludeFields.SequenceEqual(new[] { "__object", "price", "availabilityData.isActive", "properties" })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private Task<IList<PurchasedProductCatalogInfo>> GetCatalogInfosAsync(PurchasedProductCatalogContext context, IList<string> productIds)
    {
        var service = new PurchasedProductCatalogService(_mediatorMock.Object, _platformMemoryCache, _storeServiceMock.Object,
            _pricingEvaluatorServiceMock.Object, _pipelineMock.Object);

        return service.GetCatalogInfosAsync(context, productIds, CancellationToken.None);
    }

    private static PurchasedProductCatalogContext CreateContext()
    {
        return new PurchasedProductCatalogContext
        {
            StoreId = "store",
            UserId = "user",
            CurrencyCode = Usd.Code,
        };
    }

    private static PlatformMemoryCache CreatePlatformMemoryCache(bool cacheEnabled)
    {
        return new PlatformMemoryCache(
            new MemoryCache(new MemoryCacheOptions()),
            Options.Create(new CachingOptions { CacheEnabled = cacheEnabled }),
            Mock.Of<ILogger<PlatformMemoryCache>>());
    }

    private void VerifyCatalogLoads(Times times)
    {
        _mediatorMock.Verify(x => x.Send(It.IsAny<LoadProductsQuery>(), It.IsAny<CancellationToken>()), times);
    }

    private void AddCatalogProduct(string productId, decimal price, string brand = null)
    {
        _catalogProducts.Add(new ExpProduct
        {
            IndexedProduct = new CatalogProduct
            {
                Id = productId,
                IsActive = true,
                TrackInventory = true,
                Properties = brand == null
                    ? []
                    : [new Property { Name = "Brand", Values = [new PropertyValue { Value = brand }] }],
            },
            AllPrices = [new ProductPrice(Usd) { ListPrice = new Money(price, Usd) }],
            AllInventories = [new InventoryInfo { InStockQuantity = 1000 }],
        });

        _prices.Add(new Price { ProductId = productId, Currency = Usd.Code, MinQuantity = 1, List = price });
    }

    private sealed class PropertiesOnlyCatalogService(IMediator mediator, IPlatformMemoryCache platformMemoryCache, IStoreService storeService,
        IPricingEvaluatorService pricingEvaluatorService, IGenericPipelineLauncher pipeline)
        : PurchasedProductCatalogService(mediator, platformMemoryCache, storeService, pricingEvaluatorService, pipeline)
    {
        protected override IList<string> ProductIncludeFields => ["properties"];
    }
}
