using FluentValidation;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Checkout;

internal static class CheckoutValidation
{
    internal static bool TryParsePaymentMethod(string? raw, out PaymentMethod method)
    {
        if (raw is null)
        {
            method = PaymentMethod.Stripe;
            return true;
        }

        var trimmed = raw.Trim();
        if (string.Equals(trimmed, nameof(PaymentMethod.Stripe), StringComparison.OrdinalIgnoreCase))
        {
            method = PaymentMethod.Stripe;
            return true;
        }

        if (string.Equals(trimmed, nameof(PaymentMethod.CashOnDelivery), StringComparison.OrdinalIgnoreCase))
        {
            method = PaymentMethod.CashOnDelivery;
            return true;
        }

        method = default;
        return false;
    }

    internal static IRuleBuilderOptions<T, string?> PaymentMethodRule<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(raw => TryParsePaymentMethod(raw, out _))
            .WithErrorCode(OrdersErrors.InvalidPaymentMethod.Code)
            .WithMessage(OrdersErrors.InvalidPaymentMethod.Message);

    internal static IRuleBuilderOptions<T, string> CustomerIdRule<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .MaximumLength(CustomerId.MaxLength)
            .Must(id => id is null || id == id.Trim())
            .WithMessage("Customer ID must have no surrounding whitespace.");

    internal static IRuleBuilderOptions<T, string> IdempotencyKeyRule<T>(this IRuleBuilder<T, string> rule) =>
        rule.NotEmpty()
            .MaximumLength(128)
            .Must(key => key is null || key == key.Trim())
            .WithMessage("Idempotency-Key must have no surrounding whitespace.");
}

internal sealed class CheckoutAddressInputValidator : AbstractValidator<CheckoutAddressInput>
{
    public CheckoutAddressInputValidator()
    {
        RuleFor(a => a.RecipientName).NotEmpty().MaximumLength(Address.RecipientNameMaxLength);
        RuleFor(a => a.Line1).NotEmpty().MaximumLength(Address.Line1MaxLength);
        RuleFor(a => a.Line2).MaximumLength(Address.Line2MaxLength);
        RuleFor(a => a.City).NotEmpty().MaximumLength(Address.CityMaxLength);
        RuleFor(a => a.StateOrProvince).MaximumLength(Address.StateOrProvinceMaxLength);
        RuleFor(a => a.PostalCode).NotEmpty().MaximumLength(Address.PostalCodeMaxLength);
        RuleFor(a => a.Country).NotEmpty().MaximumLength(Address.CountryMaxLength);
        RuleFor(a => a.Phone).MaximumLength(Address.PhoneMaxLength);
    }
}
