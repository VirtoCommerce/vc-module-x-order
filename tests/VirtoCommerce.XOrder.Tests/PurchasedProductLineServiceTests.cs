using System;
using System.Threading.Tasks;
using FluentAssertions;
using Moq;
using VirtoCommerce.OrdersModule.Data.Repositories;
using VirtoCommerce.Platform.Core.Caching;
using VirtoCommerce.XOrder.Core.Models;
using VirtoCommerce.XOrder.Data.Services;
using Xunit;

namespace VirtoCommerce.XOrder.Tests;

public class PurchasedProductLineServiceTests
{
    [Theory]
    [InlineData(null, "customer", null)]
    [InlineData("store", null, null)]
    [InlineData("store", "", "")]
    public async Task GetLinesAsync_WithoutStoreOrBuyerScope_Throws(string storeId, string customerId, string organizationId)
    {
        // Without a scope the query would read every buyer's orders.
        var service = new PurchasedProductLineService(() => Mock.Of<IOrderRepository>(), Mock.Of<IPlatformMemoryCache>());
        var criteria = new PurchasedProductCriteria { StoreId = storeId, CustomerId = customerId, OrganizationId = organizationId };

        var act = () => service.GetLinesAsync(criteria);

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
