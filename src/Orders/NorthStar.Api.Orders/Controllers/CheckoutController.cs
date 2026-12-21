using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Api.Orders.Contracts;
using NorthStar.Application.Orders.Checkout;

namespace NorthStar.Api.Orders.Controllers;

[Authorize]
[Route("api/checkout")]
public sealed class CheckoutController(ISender sender) : OrdersControllerBase
{
    [HttpGet("summary")]
    [ProducesResponseType<CheckoutSummaryDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Summary(
        CancellationToken cancellationToken,
        [FromQuery] string? shippingMethodCode = null,
        [FromQuery] string? couponCode = null,
        [FromQuery] string? country = null,
        [FromQuery] string? state = null) =>
        Respond(await sender.Send(
            new GetCheckoutSummaryQuery(CurrentUserId, shippingMethodCode, couponCode, country, state),
            cancellationToken));

    [HttpPost("validate")]
    [ProducesResponseType<CheckoutValidationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Validate(
        [FromBody] ValidateCheckoutRequest request,
        CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new ValidateCheckoutCommand(
                CurrentUserId,
                request.ShippingAddress?.ToInput()!,
                request.BillingAddress?.ToInput(),
                request.ShippingMethodCode,
                request.CouponCode,
                request.ExpectedTotal,
                request.PaymentMethod),
            cancellationToken));

    [HttpPost("place-order")]
    [EnableRateLimiting(AuthPolicies.CheckoutRateLimit)]
    [ProducesResponseType<PlaceOrderResultDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> PlaceOrder(
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromBody] PlaceOrderRequest request,
        CancellationToken cancellationToken)
    {
        var result = await sender.Send(
            new PlaceOrderCommand(
                CurrentUserId,
                idempotencyKey ?? string.Empty,
                request.ShippingAddress?.ToInput()!,
                request.BillingAddress?.ToInput(),
                request.ShippingMethodCode,
                request.CouponCode,
                request.ExpectedTotal,
                request.PaymentMethod),
            cancellationToken);

        return RespondCreated(result, OrdersController.DetailRoute, value => new { orderId = value.Order.Id });
    }
}
