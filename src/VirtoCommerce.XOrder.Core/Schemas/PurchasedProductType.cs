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
        Description = "A product the buyer has bought, aggregated across their orders. Cancelled orders are not counted.";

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

        Field<PriceType>("currentPrice")
            .Description("Price of the product now; null when the catalog has no price for it")
            .Resolve(context => context.Source.CurrentPrice);

        Field(x => x.AvailableQuantity, nullable: true).Description("Units available now; null when the product is no longer in the catalog or its stock is not tracked");

        Field(x => x.ReorderIntervalDays, nullable: true).Description("Average days between orders of the product");
        Field(x => x.IsReorderDue, nullable: false).Description("The usual time between orders of the product has (almost) passed since the last one");
        Field(x => x.IsPriceChanged, nullable: false).Description("The current price for the last ordered quantity differs from the last price paid");
        Field(x => x.IsLowStock, nullable: false).Description("Stock is at or below the store's low stock threshold");

        Field<NonNullGraphType<ListGraphType<NonNullGraphType<PurchasedProductOrderType>>>>("orders")
            .Description("Every order line with the product, cancelled ones included, newest first")
            .Resolve(context => context.Source.Lines);
    }
}
