using System.Collections.Generic;

namespace VirtoCommerce.XOrder.Core.Models
{
    public class AuthorizePaymentResult : PaymentResult
    {
        /// <summary>
        /// True when the payment waits for the customer to confirm it with the bank (3-D Secure): at
        /// <see cref="ActionRedirectUrl"/>, or in the page with the provider's <see cref="PublicParameters"/>.
        /// </summary>
        public bool RequiresAction { get; set; }

        public string ActionRedirectUrl { get; set; }

        public Dictionary<string, string> PublicParameters { get; set; } = [];
    }
}
