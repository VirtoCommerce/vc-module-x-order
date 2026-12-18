using GraphQL.Types;
using VirtoCommerce.OrdersModule.Core.Model;
using VirtoCommerce.Platform.Core.Settings;
using VirtoCommerce.Xapi.Core.Extensions;
using VirtoCommerce.Xapi.Core.Schemas;
using VirtoCommerce.XOrder.Core.Models;
using OrderSettings = VirtoCommerce.OrdersModule.Core.ModuleConstants.Settings.General;

namespace VirtoCommerce.XOrder.Core.Schemas;

public class PurchasedProductOrderType : ExtendableGraphType<PurchasedProductLine>
{
    public PurchasedProductOrderType(ILocalizableSettingService localizableSettingService)
    {
        Name = "PurchasedProductOrder";
        Description = "An order with the purchased product";

        Field(x => x.OrderId, nullable: false).Description("Order Id");
        Field(x => x.OrderNumber, nullable: false).Description("Order number");
        Field(x => x.OrderDate, nullable: false).Description("Date the order was placed");
        LocalizedField(x => x.OrderStatus, OrderSettings.OrderStatus, localizableSettingService, nullable: true);
        Field(x => x.IsCancelled, nullable: false).Description("The order or this line was cancelled, so it is not counted in the totals");
        Field(x => x.Quantity, nullable: false).Description("Quantity ordered");

        Field<NonNullGraphType<BooleanGraphType>>("showPlacedPrice")
            .Description("Indicates whether the placed price should be visible to the customer")
            .Resolve(context => context.Source.IsDiscountAmountRounded);

        Field<NonNullGraphType<MoneyType>>("placedPrice")
            .Description("Unit price paid, after the line discount")
            .Resolve(context => context.Source.PlacedPrice.ToMoney(context.GetCurrencyByCode(context.Source.Currency)));

        Field<NonNullGraphType<MoneyType>>("placedPriceWithTax")
            .Description("Unit price paid with tax, after the line discount")
            .Resolve(context => context.Source.PlacedPriceWithTax.ToMoney(context.GetCurrencyByCode(context.Source.Currency)));
    }
}
