using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Application.Orders.Commands;

namespace NorthStar.Api.Orders.Controllers;

/// <summary>
/// Server-to-server payment provider webhook endpoint.
/// Authenticates callers via cryptographic signature verification rather than JWT or frontend redirects.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/orders/payments/webhook")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public sealed class PaymentWebhooksController(ISender sender) : ControllerBase
{
    public const string SignatureHeaderName = "X-Payment-Signature";
    public const string TimestampHeaderName = "X-Payment-Timestamp";
    private const int MaxPayloadBytes = 64 * 1024;

    [HttpPost]
    [EnableRateLimiting(AuthPolicies.WebhookRateLimit)]
    [RequestSizeLimit(MaxPayloadBytes)]
    [ProducesResponseType<PaymentWebhookResultDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        string rawPayload;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            rawPayload = await reader.ReadToEndAsync(cancellationToken);
        }

        var signature = Request.Headers[SignatureHeaderName].ToString();
        var timestamp = Request.Headers[TimestampHeaderName].ToString();

        var result = await sender.Send(
            new ProcessPaymentWebhookCommand(rawPayload, signature, timestamp),
            cancellationToken);

        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }
}
