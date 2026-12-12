using FluentValidation;
using MediatR;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Checkout;

public sealed record ValidateCheckoutCommand(
    string CustomerId,
    CheckoutAddressInput ShippingAddress,
    CheckoutAddressInput? BillingAddress,
    string ShippingMethodCode,
    string? CouponCode = null,
    decimal? ExpectedTotal = null,
    string? PaymentMethod = null) : OrdersRequest<CheckoutValidationResultDto>;

public sealed class ValidateCheckoutCommandValidator : AbstractValidator<ValidateCheckoutCommand>
{
    public ValidateCheckoutCommandValidator()
    {
        RuleFor(c => c.CustomerId).CustomerIdRule();
        RuleFor(c => c.ShippingAddress).NotNull().SetValidator(new CheckoutAddressInputValidator()!);
        RuleFor(c => c.BillingAddress).SetValidator(new CheckoutAddressInputValidator()!).When(c => c.BillingAddress is not null);
        RuleFor(c => c.ShippingMethodCode).NotEmpty().MaximumLength(ShippingSelection.MethodCodeMaxLength);
        RuleFor(c => c.CouponCode).MaximumLength(Order.CouponCodeMaxLength);
        RuleFor(c => c.ExpectedTotal).GreaterThanOrEqualTo(0m).When(c => c.ExpectedTotal.HasValue);
        RuleFor(c => c.PaymentMethod).PaymentMethodRule();
    }
}

internal sealed class ValidateCheckoutCommandHandler(CheckoutPricingService pricingService)
    : IRequestHandler<ValidateCheckoutCommand, Result<CheckoutValidationResultDto>>
{
    public async Task<Result<CheckoutValidationResultDto>> Handle(
        ValidateCheckoutCommand request, CancellationToken cancellationToken)
    {
        var evaluated = await pricingService.EvaluateAsync(
            request.CustomerId,
            request.ShippingMethodCode,
            request.CouponCode,
            request.ShippingAddress.Country,
            request.ShippingAddress.StateOrProvince,
            request.ExpectedTotal,
            requireAllItemsAvailable: true,
            cancellationToken);

        return evaluated.IsSuccess
            ? Result<CheckoutValidationResultDto>.Success(new CheckoutValidationResultDto(true, evaluated.Value.Summary))
            : Result<CheckoutValidationResultDto>.Failure(evaluated.Errors);
    }
}
