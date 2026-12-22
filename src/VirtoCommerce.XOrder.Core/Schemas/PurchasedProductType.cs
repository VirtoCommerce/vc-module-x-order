using System;
using GraphQL.Types;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Schemas;
using VirtoCommerce.XCatalog.Core.Schemas;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Schemas;

public class PurchasedProductType : ExtendableGraphType<ExpPurchasedProduct>
{
    public PurchasedProductType()
    {
        Name = "PurchasedProduct";
        Description = "A product the buyer has bought, aggregated across the orders in the query's scope. Cancelled orders and lines are not counted.";

        Field(x => x.ProductId, nullable: false).Description("Product Id");
        Field(x => x.Name, nullable: true).Description("Product name as of the last order");
        Field(x => x.Sku, nullable: true).Description("SKU as of the last order");
        Field(x => x.ImageUrl, nullable: true).Description("Image as of the last order");
        Field(x => x.CatalogId, nullable: true);
        Field(x => x.CategoryId, nullable: true);
        Field(x => x.BrandName, nullable: true).Description("Brand from the catalog");

        Field(x => x.OrdersCount, nullable: false).Description("Number of orders with the product");
        Field(x => x.Quantity, nullable: false).Description("Units ordered in total");
        Field(x => x.LastOrderedDate, nullable: false).Description("Date of the last order with the product");

        Field(x => x.LastQuantity, nullable: false).Description("Units in the last order with the product");

        Field<NonNullGraphType<BooleanGraphType>>("showLastPlacedPrice")
            .Description("Indicates whether the last placed price should be visible to the customer")
            .Resolve(context => context.Source.LastLine.IsDiscountAmountRounded);

        Field<NonNullGraphType<MoneyType>>("lastPlacedPrice")
            .Description("Unit price paid in the last order, after the line discount")
            .Resolve(context => context.Source.LastLine.PlacedPrice.ToMoney(context.GetCurrencyByCode(context.Source.LastLine.Currency)));

        Field<NonNullGraphType<MoneyType>>("lastPlacedPriceWithTax")
            .Description("Unit price paid with tax in the last order, after the line discount")
            .Resolve(context => context.Source.LastLine.PlacedPriceWithTax.ToMoney(context.GetCurrencyByCode(context.Source.LastLine.Currency)));

        Field<NonNullGraphType<MoneyType>>("lastListPrice")
            .Description("Catalog price before discounts, at the last ordered quantity, as of the last order")
            .Resolve(context => context.Source.LastLine.Price.ToMoney(context.GetCurrencyByCode(context.Source.LastLine.Currency)));

        Field<MoneyType>("currentListPrice")
            .Description("Catalog price before discounts, at the last ordered quantity, now; null when the product is no longer sold, has no price, is configurable or is priced in another currency than the last order")
            .Resolve(context => context.Source.CurrentListPrice);

        ExtendableField<PriceType>("currentPrice",
            "Price of the product now; null when the product is no longer sold (deleted or inactive) or has no price",
            resolve: context => context.Source.CurrentPrice);

        Field(x => x.AvailableQuantity, nullable: true).Description("Units available now; null when the product is no longer sold (deleted or inactive) or its stock is not tracked");

        Field<IntGraphType>("reorderIntervalDays")
            .Description("Average days between orders of the product")
            .Resolve(context => context.Source.ReorderIntervalDays is { } days ? Math.Max(1, (int)Math.Round(days, MidpointRounding.AwayFromZero)) : null);
        Field(x => x.IsReorderDue, nullable: false).Description("The usual time between orders of the product has (almost) passed since the last one");
        Field(x => x.IsPriceChanged, nullable: false).Description("The catalog price before discounts, at the last ordered quantity, changed since the last order: currentListPrice differs from lastListPrice. False when currentListPrice is null");
        Field(x => x.IsLowStock, nullable: false).Description("Stock is at or below the store's low stock threshold");

        ExtendableField<NonNullGraphType<ListGraphType<NonNullGraphType<PurchasedProductOrderType>>>>("orders",
            "Every order line with the product, cancelled ones included, newest first",
            resolve: context => context.Source.Lines);
    }
}
