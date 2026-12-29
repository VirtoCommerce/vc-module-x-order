using System;
using System.Linq;
using FluentValidation;
using VirtoCommerce.PaymentModule.Core.Model;
using VirtoCommerce.XOrder.Core.Models;

namespace VirtoCommerce.XOrder.Core.Validators
{
    public class PaymentRequestValidator : AbstractValidator<PaymentInfo>
    {
        // A payment that holds or has held the money, or was cancelled, is finished: paying it again would charge the customer twice.
        // Declined and Error are not here, so the customer can try again.
        private readonly PaymentStatus[] _invalidStates =
        [
            PaymentStatus.Authorized,
            PaymentStatus.Paid,
            PaymentStatus.PartiallyRefunded,
            PaymentStatus.Refunded,
            PaymentStatus.Voided,
            PaymentStatus.Cancelled,
        ];

        public PaymentRequestValidator()
        {
            RuleFor(x => x.CustomerOrder)
                .NotNull()
                .WithMessage(OrderErrorDescriber.OrderNotFound());

            RuleFor(x => x.Payment)
                .NotNull()
                .WithMessage(OrderErrorDescriber.PaymentNotFound());

            RuleFor(x => x.Payment.PaymentMethod)
                .NotNull()
                .WithMessage(x => OrderErrorDescriber.PaymentMethodNotFound(x.Payment.GatewayCode))
                .When(x => x.Payment != null);

            RuleFor(x => x.Payment.PaymentMethod.IsActive)
                .Equal(true)
                .WithMessage(x => OrderErrorDescriber.PaymentMethodInactive(x.Payment.GatewayCode))
                .When(x => x.Payment?.PaymentMethod != null);

            RuleFor(x => x.Store)
                .NotNull()
                .WithMessage(OrderErrorDescriber.StoreNotFound());

            RuleFor(x => x)
                .Custom((request, context) =>
                {
                    if (_invalidStates.Contains(request.Payment.PaymentStatus))
                    {
                        context.AddFailure(OrderErrorDescriber.InvalidStatus(request.Payment.PaymentStatus));
                    }
                })
                .When(x => x.Payment != null);
        }
    }
}
