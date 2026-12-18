using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using GraphQL;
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
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.OrdersModule.Core.Services;
using VirtoCommerce.Platform.Caching;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.StoreModule.Core.Model;
using VirtoCommerce.StoreModule.Core.Services;
using VirtoCommerce.Xapi.Core.Models;
using VirtoCommerce.XCatalog.Core.Models;
using VirtoCommerce.XCatalog.Core.Queries;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Core.Queries;
using VirtoCommerce.XOrder.Data.Queries;
using Xunit;
using Price = VirtoCommerce.PricingModule.Core.Model.Price;
using PricelistAssignment = VirtoCommerce.PricingModule.Core.Model.PricelistAssignment;
using XOrderSettings = VirtoCommerce.XOrder.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Tests.Queries;

public class SearchPurchasedProductsQueryHandlerTests
{
    private const string StoreId = "store";
    private const string UserId = "user";

    private static readonly DateTime Now = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Currency Usd = new(Language.InvariantLanguage, "USD") { RoundingPolicy = new DefaultMoneyRoundingPolicy() };

    private readonly Mock<IPurchasedProductHistoryService> _historyServiceMock = new();
    private readonly Mock<IMediator> _mediatorMock = new();
    private readonly Mock<IStoreService> _storeServiceMock = new();
    private readonly TimeProvider _timeProvider = Mock.Of<TimeProvider>(x => x.GetUtcNow() == new DateTimeOffset(Now));
    private PlatformMemoryCache _platformMemoryCache = CreatePlatformMemoryCache(cacheEnabled: true);

    private readonly List<PurchasedProductSummary> _summaries = [];
    private readonly List<PurchasedProductLine> _lines = [];
    private readonly List<ExpProduct> _catalogProducts = [];
    private PurchasedProductHistoryRequest _criteria;

    public SearchPurchasedProductsQueryHandlerTests()
    {
        _historyServiceMock
            .Setup(x => x.GetSummariesAsync(It.IsAny<PurchasedProductHistoryRequest>()))
            .Callback<PurchasedProductHistoryRequest>(criteria => _criteria = criteria)
            .ReturnsAsync(_summaries);

        _historyServiceMock
            .Setup(x => x.GetLinesAsync(It.IsAny<PurchasedProductHistoryRequest>(), It.IsAny<IList<string>>()))
            .ReturnsAsync((PurchasedProductHistoryRequest _, IList<string> productIds) => _lines.Where(x => productIds.Contains(x.ProductId)).ToList());

        _mediatorMock
            .Setup(x => x.Send(It.IsAny<LoadProductsQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LoadProductsQuery query, CancellationToken _) =>
                new LoadProductResponse(_catalogProducts.Where(x => query.ObjectIds.Contains(x.Id)).ToList()));

        SetLowStockThreshold(50);
    }

    [Fact]
    public async Task Handle_MapsTheSummaryOfEachProduct()
    {
        var summary = AddProduct("p1", daysAgo: 10, quantity: 3, price: 12m, name: "Cordless drill", sku: "SKU-1");
        summary.OrdersCount = 2;
        summary.Quantity = 5;

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Should().ContainSingle().Subject;
        product.ProductId.Should().Be("p1");
        product.Name.Should().Be("Cordless drill");
        product.Sku.Should().Be("SKU-1");
        product.OrdersCount.Should().Be(2);
        product.Quantity.Should().Be(5);
        product.LastQuantity.Should().Be(3);
        product.LastLine.Should().BeSameAs(summary.LastLine);
        product.LastOrderedDate.Should().Be(OrderDate(10));
    }

    [Theory]
    [InlineData(17, true)]
    [InlineData(16, false)]
    public async Task Handle_ReorderDue_WhenMostOfTheUsualIntervalHasPassed(int daysSinceLastOrder, bool expectedDue)
    {
        // Ordered on three days 20 days apart: due from round(20 * 0.85) = 17 days after the last one.
        AddProduct("p1", daysAgo: daysSinceLastOrder, firstDaysAgo: daysSinceLastOrder + 40, orderDaysCount: 3);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Should().ContainSingle().Subject;
        product.ReorderIntervalDays.Should().Be(20);
        product.IsReorderDue.Should().Be(expectedDue);
    }

    [Fact]
    public async Task Handle_OrderedOnOneDay_HasNoReorderInterval()
    {
        var summary = AddProduct("p1", daysAgo: 1);
        summary.OrdersCount = 2;

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Should().ContainSingle().Subject;
        product.ReorderIntervalDays.Should().BeNull();
        product.IsReorderDue.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_RepeatOrderOnTheSameDay_DoesNotShortenTheInterval()
    {
        var summary = AddProduct("p1", daysAgo: 0, firstDaysAgo: 30, orderDaysCount: 2);
        summary.OrdersCount = 3;

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Should().ContainSingle().Subject;
        product.ReorderIntervalDays.Should().Be(30);
        product.IsReorderDue.Should().BeFalse();
    }

    [Theory]
    [InlineData("10.04", false)]
    [InlineData("10.05", true)]
    [InlineData("9.90", true)]
    public async Task Handle_PriceChanged_FromHalfAPercent(string currentPrice, bool expectedChanged)
    {
        AddProduct("p1", daysAgo: 3, price: 10m);
        AddCatalogProduct("p1", decimal.Parse(currentPrice, CultureInfo.InvariantCulture));

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        response.Results.Single().IsPriceChanged.Should().Be(expectedChanged);
    }

    [Fact]
    public async Task Handle_PriceInAnotherCurrency_IsNotComparedWithThePricePaid()
    {
        AddProduct("p1", daysAgo: 3, price: 10m, currency: "EUR");
        AddCatalogProduct("p1", price: 20m);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Single();
        product.CurrentPrice.ActualPrice.Amount.Should().Be(20m);
        product.IsPriceChanged.Should().BeFalse();
    }

    [Theory]
    [InlineData(100, "8", false)]
    [InlineData(100, "10", true)]
    [InlineData(1, "10", false)]
    public async Task Handle_PriceChanged_ComparesWithTheTierOfTheLastQuantity(int quantity, string pricePaid, bool expectedChanged)
    {
        AddProduct("p1", daysAgo: 3, quantity, decimal.Parse(pricePaid, CultureInfo.InvariantCulture));
        AddCatalogProduct("p1", price: 10m, tierPrices: [(1, 10m), (100, 8m)]);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        response.Results.Single().IsPriceChanged.Should().Be(expectedChanged);
    }

    [Theory]
    [InlineData(true, 30, 30, true)]
    [InlineData(true, 0, 30, true)]
    [InlineData(true, 31, 30, false)]
    [InlineData(false, 0, 30, false)]
    public async Task Handle_LowStock_AtOrBelowTheStoreThreshold(bool trackInventory, long inStock, int threshold, bool expectedLowStock)
    {
        SetLowStockThreshold(threshold);
        AddProduct("p1", daysAgo: 3);
        AddCatalogProduct("p1", price: 10m, inStock: inStock, trackInventory: trackInventory);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Single();
        product.IsLowStock.Should().Be(expectedLowStock);
        product.AvailableQuantity.Should().Be(trackInventory ? inStock : null);
    }

    [Fact]
    public async Task Handle_ProductNoLongerInCatalog_HasNoCurrentPriceOrStock()
    {
        AddProduct("p1", daysAgo: 3);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Single();
        product.CurrentPrice.Should().BeNull();
        product.AvailableQuantity.Should().BeNull();
        product.BrandName.Should().BeNull();
        product.IsLowStock.Should().BeFalse();
        product.IsPriceChanged.Should().BeFalse();
    }

    [Fact]
    public async Task Handle_InactiveProduct_HasNoCurrentPriceOrStock()
    {
        AddProduct("p1", daysAgo: 3);
        AddCatalogProduct("p1", price: 20m, isActive: false);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        var product = response.Results.Single();
        product.CurrentPrice.Should().BeNull();
        product.AvailableQuantity.Should().BeNull();
        product.IsPriceChanged.Should().BeFalse();
    }

    [Theory]
    [InlineData("drill", "p1")]
    [InlineData("SKU-2", "p2")]
    [InlineData("acme", "p1")]
    [InlineData("acme drill", "p1")]
    [InlineData("acme saw", null)]
    public async Task Handle_Keyword_MatchesNameSkuOrBrand(string keyword, string expectedProductId)
    {
        AddProduct("p1", daysAgo: 3, name: "Cordless drill", sku: "SKU-1");
        AddProduct("p2", daysAgo: 3, name: "Hand saw", sku: "SKU-2");
        AddCatalogProduct("p1", price: 10m, brand: "Acme");
        AddCatalogProduct("p2", price: 10m, brand: "Toolco");

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Keyword = keyword });

        var expectedProductIds = expectedProductId == null ? Array.Empty<string>() : new[] { expectedProductId };
        response.Results.Select(x => x.ProductId).Should().Equal(expectedProductIds);
    }

    [Fact]
    public async Task Handle_QuickFilter_FiltersResultsAndCountsEveryFilterForTheKeyword()
    {
        AddProduct("p1", daysAgo: 3, name: "Drill A");
        AddProduct("p2", daysAgo: 3, name: "Drill B");
        AddProduct("p3", daysAgo: 3, name: "Saw");
        AddCatalogProduct("p1", price: 12m);
        AddCatalogProduct("p2", price: 10m, inStock: 5);
        AddCatalogProduct("p3", price: 15m, inStock: 1);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery
        {
            Keyword = "drill",
            QuickFilter = PurchasedProductQuickFilter.LowStock,
        });

        response.Results.Select(x => x.ProductId).Should().Equal("p2");
        response.TotalCount.Should().Be(1);
        response.QuickFilters.Select(x => (x.Name, x.Count)).Should().Equal(
            (PurchasedProductQuickFilter.All, 2),
            (PurchasedProductQuickFilter.ReorderDue, 0),
            (PurchasedProductQuickFilter.PriceChanged, 1),
            (PurchasedProductQuickFilter.LowStock, 1));
    }

    [Fact]
    public async Task Handle_UnknownQuickFilter_ReturnsNothing()
    {
        AddProduct("p1", daysAgo: 3);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { QuickFilter = "unknown" });

        response.Results.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null, new[] { "p2", "p3", "p1" })]
    [InlineData("lastOrderedDate:asc", new[] { "p1", "p3", "p2" })]
    [InlineData("quantity:desc", new[] { "p3", "p1", "p2" })]
    [InlineData("quantity", new[] { "p2", "p1", "p3" })]
    [InlineData("name", new[] { "p1", "p2", "p3" })]
    [InlineData("name:desc", new[] { "p3", "p2", "p1" })]
    [InlineData("price:desc", new[] { "p2", "p1", "p3" })]
    [InlineData("price", new[] { "p1", "p2", "p3" })]
    public async Task Handle_Sort(string sort, string[] expectedProductIds)
    {
        AddProduct("p1", daysAgo: 30, quantity: 5, name: "Anchor");
        AddProduct("p2", daysAgo: 1, quantity: 1, name: "Bolt");
        AddProduct("p3", daysAgo: 10, quantity: 9, name: "Clamp");
        AddCatalogProduct("p1", price: 5m);
        AddCatalogProduct("p2", price: 50m);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Sort = sort });

        response.Results.Select(x => x.ProductId).Should().Equal(expectedProductIds);
    }

    [Fact]
    public async Task Handle_Paging_ReturnsThePageAndTheTotal()
    {
        for (var i = 1; i <= 5; i++)
        {
            AddProduct($"p{i}", daysAgo: i);
        }

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Skip = 2, Take = 2 });

        response.TotalCount.Should().Be(5);
        response.Results.Select(x => x.ProductId).Should().Equal("p3", "p4");
    }

    [Fact]
    public async Task Handle_ProductIds_ReturnsOnlyThoseProducts()
    {
        AddProduct("p1", daysAgo: 3);
        AddProduct("p2", daysAgo: 3);

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { ProductIds = ["P2"] });

        response.Results.Select(x => x.ProductId).Should().Equal("p2");
    }

    [Theory]
    [InlineData("items.orders.orderNumber")]
    [InlineData("edges.node.orders.orderNumber")]
    public async Task Handle_OrdersRequested_ReadsTheOrderLinesOfThePageProductsNewestFirst(string ordersField)
    {
        AddProduct("p1", daysAgo: 1);
        AddProduct("p2", daysAgo: 2);
        AddProduct("p3", daysAgo: 3);
        AddLine("1", daysAgo: 20, "p2");
        AddLine("2", daysAgo: 2, "p2", isCancelled: true);
        AddLine("3", daysAgo: 2, "p2");
        AddLine("4", daysAgo: 3, "p3");

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Skip = 1, Take = 1, IncludeFields = ["items.productId", ordersField] });

        var product = response.Results.Should().ContainSingle().Subject;
        product.ProductId.Should().Be("p2");
        product.Lines.Select(x => x.OrderNumber).Should().Equal("3", "2", "1");
        _historyServiceMock.Verify(x => x.GetLinesAsync(_criteria, It.Is<IList<string>>(ids => ids.SequenceEqual(new[] { "p2" }))), Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("items.ordersCount")]
    [InlineData("edges.node.ordersCount")]
    public async Task Handle_OrdersNotRequested_DoesNotReadTheOrderLines(string includeField)
    {
        AddProduct("p1", daysAgo: 1);
        AddLine("1", daysAgo: 1, "p1");

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { IncludeFields = includeField == null ? [] : [includeField] });

        response.Results.Should().ContainSingle().Which.Lines.Should().BeEmpty();
        _historyServiceMock.Verify(x => x.GetLinesAsync(It.IsAny<PurchasedProductHistoryRequest>(), It.IsAny<IList<string>>()), Times.Never);
    }

    [Fact]
    public async Task Handle_MoreProductsThanOneCatalogBatch_LoadsAllInBatches()
    {
        for (var i = 1; i <= 150; i++)
        {
            AddProduct($"p{i}", daysAgo: 1);
            AddCatalogProduct($"p{i}", price: 10m);
        }

        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Take = 150 });

        response.Results.Should().HaveCount(150).And.OnlyContain(x => x.CurrentPrice != null);
        _mediatorMock.Verify(x => x.Send(It.IsAny<LoadProductsQuery>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_SameBuyerAgain_ReusesTheCatalogData()
    {
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m, brand: "Acme");

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());
        var response = await SearchAsync(new SearchCustomerPurchasedProductsQuery { Sort = "name", Keyword = "p1" });

        var product = response.Results.Should().ContainSingle().Subject;
        product.CurrentPrice.ActualPrice.Amount.Should().Be(10m);
        product.BrandName.Should().Be("Acme");
        product.AvailableQuantity.Should().Be(1000);
        VerifyCatalogLoads(Times.Once());
    }

    [Theory]
    [InlineData("another-user", null, null, null)]
    [InlineData(null, "another-organization", null, null)]
    [InlineData(null, null, "EUR", null)]
    [InlineData(null, null, null, "de-DE")]
    public async Task Handle_AnotherUserOrganizationCurrencyOrCulture_LoadsTheCatalogAgain(string userId, string organizationId, string currencyCode, string cultureName)
    {
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m);

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());
        await SearchAsync(new SearchCustomerPurchasedProductsQuery { UserId = userId, OrganizationId = organizationId, CurrencyCode = currencyCode, CultureName = cultureName });

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Theory]
    [InlineData(nameof(Price))]
    [InlineData(nameof(PricelistAssignment))]
    [InlineData(nameof(Promotion))]
    public async Task Handle_PricesOrPromotionsChanged_LoadsTheCatalogAgain(string changed)
    {
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m);

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        Action expireRegion = changed switch
        {
            nameof(Price) => GenericCachingRegion<Price>.ExpireRegion,
            nameof(PricelistAssignment) => GenericCachingRegion<PricelistAssignment>.ExpireRegion,
            _ => GenericSearchCachingRegion<Promotion>.ExpireRegion,
        };
        expireRegion();

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_CachingDisabled_LoadsTheCatalogEveryTime()
    {
        _platformMemoryCache = CreatePlatformMemoryCache(cacheEnabled: false);
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m);

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());
        await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        VerifyCatalogLoads(Times.Exactly(2));
    }

    [Fact]
    public async Task Handle_NoCurrency_LoadsThePricesInTheStoreCurrency()
    {
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m);

        await SearchAsync(new SearchCustomerPurchasedProductsQuery());

        _mediatorMock.Verify(x => x.Send(It.Is<LoadProductsQuery>(query => query.CurrencyCode == Usd.Code), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_IncludeFieldsOverridden_StillLoadsThePriceAndTheActiveFlag()
    {
        AddProduct("p1", daysAgo: 10);
        AddCatalogProduct("p1", price: 10m);
        var handler = new PropertiesOnlyQueryHandler(_historyServiceMock.Object, _mediatorMock.Object, _storeServiceMock.Object, _timeProvider, _platformMemoryCache);

        await handler.Handle(new SearchCustomerPurchasedProductsQuery { StoreId = StoreId, UserId = UserId, Take = 20 }, CancellationToken.None);

        _mediatorMock.Verify(x => x.Send(
            It.Is<LoadProductsQuery>(query => query.IncludeFields.SequenceEqual(new[] { "price", "availabilityData.isActive", "properties" })),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Handle_CustomerQuery_ReadsTheCustomersOrdersWithinTheirOrganization()
    {
        await SearchAsync(new SearchCustomerPurchasedProductsQuery { CustomerId = UserId, OrganizationId = "org" });

        _criteria.StoreId.Should().Be(StoreId);
        _criteria.CustomerId.Should().Be(UserId);
        _criteria.OrganizationId.Should().Be("org");
    }

    [Fact]
    public async Task Handle_OrganizationQuery_ReadsAllOrdersOfTheOrganization()
    {
        await SearchAsync(new SearchOrganizationPurchasedProductsQuery { OrganizationId = "org" });

        _criteria.CustomerId.Should().BeNull();
        _criteria.OrganizationId.Should().Be("org");
    }

    [Fact]
    public async Task Handle_OrganizationQueryWithoutOrganization_ReturnsValidationError()
    {
        var act = () => SearchAsync(new SearchOrganizationPurchasedProductsQuery());

        await act.Should().ThrowAsync<ExecutionError>();
        _historyServiceMock.Verify(x => x.GetSummariesAsync(It.IsAny<PurchasedProductHistoryRequest>()), Times.Never);
    }

    [Fact]
    public async Task Handle_EmptyStoreId_ReturnsValidationError()
    {
        var handler = new SearchPurchasedProductsQueryHandler(_historyServiceMock.Object, _mediatorMock.Object, _storeServiceMock.Object, _timeProvider, _platformMemoryCache);

        var act = () => handler.Handle(new SearchCustomerPurchasedProductsQuery { StoreId = string.Empty, UserId = UserId }, CancellationToken.None);

        await act.Should().ThrowAsync<ExecutionError>();
    }

    private async Task<SearchPurchasedProductsResponse> SearchAsync(SearchPurchasedProductsQuery query)
    {
        query.StoreId = StoreId;
        query.UserId ??= UserId;
        query.Take = query.Take == 0 ? 20 : query.Take;

        var handler = new SearchPurchasedProductsQueryHandler(_historyServiceMock.Object, _mediatorMock.Object, _storeServiceMock.Object, _timeProvider, _platformMemoryCache);

        return query switch
        {
            SearchCustomerPurchasedProductsQuery customerQuery => await handler.Handle(customerQuery, CancellationToken.None),
            SearchOrganizationPurchasedProductsQuery organizationQuery => await handler.Handle(organizationQuery, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(query)),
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

    private void SetLowStockThreshold(int threshold)
    {
        var store = new Store
        {
            Id = StoreId,
            DefaultCurrency = Usd.Code,
            Settings = [new ObjectSettingEntry(XOrderSettings.PurchasedProductsLowStockThreshold) { Value = threshold }],
        };

        _storeServiceMock
            .Setup(x => x.GetAsync(It.IsAny<IList<string>>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync([store]);
    }

    private PurchasedProductSummary AddProduct(string productId, int daysAgo, int quantity = 1, decimal price = 10m,
        int? firstDaysAgo = null, int orderDaysCount = 1, string currency = "USD", string name = null, string sku = null)
    {
        var summary = new PurchasedProductSummary
        {
            ProductId = productId,
            OrdersCount = 1,
            Quantity = quantity,
            FirstOrderDate = OrderDate(firstDaysAgo ?? daysAgo),
            OrderDaysCount = orderDaysCount,
            LastQuantity = quantity,
            LastLine = CreateLine($"{productId}-last", daysAgo, productId, quantity, price, isCancelled: false, currency, name, sku),
        };

        _summaries.Add(summary);

        return summary;
    }

    private void AddLine(string orderNumber, int daysAgo, string productId, bool isCancelled = false)
    {
        _lines.Add(CreateLine(orderNumber, daysAgo, productId, quantity: 1, price: 10m, isCancelled, currency: "USD", name: null, sku: null));
    }

    private static PurchasedProductLine CreateLine(string orderNumber, int daysAgo, string productId, int quantity, decimal price,
        bool isCancelled, string currency, string name, string sku)
    {
        return new PurchasedProductLine
        {
            OrderId = $"o-{orderNumber}",
            OrderNumber = orderNumber,
            OrderDate = OrderDate(daysAgo),
            Status = isCancelled ? "Cancelled" : "Completed",
            IsCancelled = isCancelled,
            ProductId = productId,
            Name = name ?? productId,
            Sku = sku ?? productId,
            Quantity = quantity,
            PlacedPrice = price,
            PlacedPriceWithTax = price,
            Currency = currency,
        };
    }

    private static DateTime OrderDate(int daysAgo)
    {
        return Now.Date.AddDays(-daysAgo).AddHours(1);
    }

    private void AddCatalogProduct(string productId, decimal price, long inStock = 1000, bool trackInventory = true, string brand = null,
        (long Quantity, decimal Price)[] tierPrices = null, bool isActive = true)
    {
        var listPrice = new Money(price, Usd);

        var indexedProduct = new CatalogProduct
        {
            Id = productId,
            IsActive = isActive,
            TrackInventory = trackInventory,
            Properties = brand == null
                ? []
                : [new Property { Name = "Brand", Values = [new PropertyValue { Value = brand }] }],
        };

        _catalogProducts.Add(new ExpProduct
        {
            IndexedProduct = indexedProduct,
            AllPrices =
            [
                new ProductPrice(Usd)
                {
                    ListPrice = listPrice,
                    TierPrices = tierPrices?.Select(x => new TierPrice(listPrice, new Money(x.Price, Usd), x.Quantity)).ToList() ?? [],
                },
            ],
            AllInventories = [new InventoryInfo { InStockQuantity = inStock }],
        });
    }

    private sealed class PropertiesOnlyQueryHandler(
        IPurchasedProductHistoryService purchasedProductHistoryService,
        IMediator mediator,
        IStoreService storeService,
        TimeProvider timeProvider,
        IPlatformMemoryCache platformMemoryCache)
        : SearchPurchasedProductsQueryHandler(purchasedProductHistoryService, mediator, storeService, timeProvider, platformMemoryCache)
    {
        protected override IList<string> ProductIncludeFields => ["properties"];
    }
}
