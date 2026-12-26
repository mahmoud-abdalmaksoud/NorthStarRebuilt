using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Application.Payments.Commands;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Application.Payments.Queries;

namespace NorthStar.Api.Payments.Controllers;

[Authorize]
[Route("api/payments")]
public sealed class PaymentsController(ISender sender) : PaymentsControllerBase
{
    /// <summary>
    /// Creates (or returns an existing active) Stripe Checkout Session for a pending order
    /// using strictly server-side order data. Never accepts a client-supplied payable amount.
    /// </summary>
    [HttpPost("orders/{orderId:guid}/checkout-session")]
    [EnableRateLimiting(AuthPolicies.CheckoutRateLimit)]
    [ProducesResponseType<InitiatedCheckoutPaymentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateCheckoutSession(
        Guid orderId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new InitiateCheckoutPaymentForOrderCommand(orderId, CurrentUserId, CanManageOrders, idempotencyKey),
            cancellationToken));

    /// <summary>
    /// Returns the latest payment record for an order owned by the authenticated customer (or any order for Admin).
    /// </summary>
    [HttpGet("orders/{orderId:guid}")]
    [ProducesResponseType<PaymentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetByOrderId(Guid orderId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new GetPaymentByOrderIdQuery(orderId, CurrentUserId, IsAdmin),
            cancellationToken));

    /// <summary>
    /// Read-only status endpoint for frontend return/success/cancel pages.
    /// Never confirms payment on redirect; payment confirmation comes strictly from verified Stripe webhooks.
    /// </summary>
    [HttpGet("sessions/{sessionId}")]
    [ProducesResponseType<CheckoutSessionStatusDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSessionStatus(string sessionId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new GetCheckoutSessionStatusQuery(sessionId, CurrentUserId, IsAdmin),
            cancellationToken));
}
