using FluentValidation;
using MediatR;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Checkout;

public sealed record GetCheckoutSummaryQuery(
    string CustomerId,
    string? ShippingMethodCode = null,
    string? CouponCode = null,
    string? ShippingCountry = null,
    string? ShippingStateOrProvince = null) : OrdersRequest<CheckoutSummaryDto>;

public sealed class GetCheckoutSummaryQueryValidator : AbstractValidator<GetCheckoutSummaryQuery>
{
    public GetCheckoutSummaryQueryValidator()
    {
        RuleFor(q => q.CustomerId).CustomerIdRule();
        RuleFor(q => q.ShippingMethodCode).MaximumLength(ShippingSelection.MethodCodeMaxLength);
        RuleFor(q => q.CouponCode).MaximumLength(Order.CouponCodeMaxLength);
        RuleFor(q => q.ShippingCountry).MaximumLength(Address.CountryMaxLength);
        RuleFor(q => q.ShippingStateOrProvince).MaximumLength(Address.StateOrProvinceMaxLength);
    }
}

internal sealed class GetCheckoutSummaryQueryHandler(CheckoutPricingService pricingService)
    : IRequestHandler<GetCheckoutSummaryQuery, Result<CheckoutSummaryDto>>
{
    public async Task<Result<CheckoutSummaryDto>> Handle(
        GetCheckoutSummaryQuery request, CancellationToken cancellationToken)
    {
        var evaluated = await pricingService.EvaluateAsync(
            request.CustomerId,
            request.ShippingMethodCode,
            request.CouponCode,
            request.ShippingCountry,
            request.ShippingStateOrProvince,
            expectedTotal: null,
            requireAllItemsAvailable: false,
            cancellationToken);

        return evaluated.IsSuccess
            ? Result<CheckoutSummaryDto>.Success(evaluated.Value.Summary)
            : Result<CheckoutSummaryDto>.Failure(evaluated.Errors);
    }
}
