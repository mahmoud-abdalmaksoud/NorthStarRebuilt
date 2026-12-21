using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Application.Payments.Commands;

namespace NorthStar.Api.Payments.Controllers;

/// <summary>
/// Authoritative Stripe server-to-server webhook endpoint.
/// Verifies the raw request body using the Stripe-Signature header via Stripe.net EventUtility.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/payments/webhooks/stripe")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public sealed class StripeWebhooksController(ISender sender) : ControllerBase
{
    public const string StripeSignatureHeaderName = "Stripe-Signature";
    private const int MaxPayloadBytes = 256 * 1024;

    [HttpPost]
    [EnableRateLimiting(AuthPolicies.WebhookRateLimit)]
    [RequestSizeLimit(MaxPayloadBytes)]
    [ProducesResponseType<StripeWebhookResultDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Receive(CancellationToken cancellationToken)
    {
        string rawPayload;
        using (var reader = new StreamReader(Request.Body, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true))
        {
            rawPayload = await reader.ReadToEndAsync(cancellationToken);
        }

        var signatureHeader = Request.Headers[StripeSignatureHeaderName].ToString();

        var result = await sender.Send(
            new ProcessStripeWebhookCommand(rawPayload, signatureHeader),
            cancellationToken);

        return result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }
}
