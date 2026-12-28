using VirtoCommerce.PaymentModule.Core.Model;

namespace VirtoCommerce.XOrder.Tests.Helpers.Stubs
{
    /// <summary>A payment method that can save a card (<see cref="ISupportStoredCredentialFlow"/>).</summary>
    public class StubStoredCardPaymentMethod(string code) : StubPaymentMethod(code), ISupportStoredCredentialFlow
    {
    }
}
