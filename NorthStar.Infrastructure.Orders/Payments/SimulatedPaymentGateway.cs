using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Common;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.Abstractions;

namespace NorthStar.Infrastructure.Orders.Payments;

/// <summary>
/// Default pluggable payment provider adapter implementing deterministic idempotent payment intents
/// and strict HMAC-SHA256 webhook signature + timestamp verification.
/// Ready to be replaced by Stripe/Adyen or a dedicated Payments module without modifying Orders domain/application code.
/// </summary>
public sealed class SimulatedPaymentGateway(
    PaymentGatewayOptions options,
    ILogger<SimulatedPaymentGateway>? logger = null) : IPaymentGateway
{
    private readonly ILogger<SimulatedPaymentGateway> _logger = logger ?? NullLogger<SimulatedPaymentGateway>.Instance;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public string ProviderName => "simulated";

    public Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(
        CreatePaymentIntentRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Deterministic ID derived from IdempotencyKey guarantees duplicate provider calls never create distinct charges.
        var suffix = ComputeShortHash(request.IdempotencyKey);
        var paymentIntentId = $"pi_sim_{suffix}";
        var clientSecret = $"{paymentIntentId}_secret_{ComputeShortHash($"{request.IdempotencyKey}:{request.OrderId:N}")}";

        return Task.FromResult(Result<PaymentIntentResult>.Success(
            new PaymentIntentResult(ProviderName, paymentIntentId, clientSecret, "requires_payment_method")));
    }

    public Task<Result<bool>> CancelPaymentIntentAsync(string paymentIntentId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Result<bool>.Success(true));
    }

    public Task<Result<RefundPaymentResult>> RefundAsync(
        RefundPaymentRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var refundId = $"re_sim_{ComputeShortHash(request.IdempotencyKey)}";
        return Task.FromResult(Result<RefundPaymentResult>.Success(
            new RefundPaymentResult(ProviderName, refundId, "succeeded")));
    }

    public Result<VerifiedPaymentWebhookEvent> VerifyWebhook(
        string rawPayload, string? signatureHeader, string? timestampHeader, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(rawPayload) ||
            string.IsNullOrWhiteSpace(signatureHeader) ||
            string.IsNullOrWhiteSpace(timestampHeader) ||
            string.IsNullOrWhiteSpace(options.WebhookSecret))
        {
            _logger.LogWarning("Payment webhook rejected: missing required headers, payload, or configured secret. PaymentProvider={PaymentProvider}", ProviderName);
            return Result<VerifiedPaymentWebhookEvent>.Failure(OrdersErrors.InvalidWebhookSignature);
        }

        if (!long.TryParse(timestampHeader.Trim(), out var unixSeconds))
        {
            _logger.LogWarning("Payment webhook rejected: invalid timestamp header format. PaymentProvider={PaymentProvider}", ProviderName);
            return Result<VerifiedPaymentWebhookEvent>.Failure(OrdersErrors.InvalidWebhookSignature);
        }

        var eventTimestamp = DateTimeOffset.FromUnixTimeSeconds(unixSeconds).UtcDateTime;
        if (Math.Abs((utcNow - eventTimestamp).TotalSeconds) > options.WebhookToleranceSeconds)
        {
            _logger.LogWarning("Payment webhook rejected: timestamp outside tolerance window ({ToleranceSeconds}s). PaymentProvider={PaymentProvider}",
                options.WebhookToleranceSeconds, ProviderName);
            return Result<VerifiedPaymentWebhookEvent>.Failure(OrdersErrors.InvalidWebhookSignature);
        }

        var expectedSignature = ComputeSignature(rawPayload, timestampHeader.Trim(), options.WebhookSecret);
        var providedBytes = Encoding.ASCII.GetBytes(signatureHeader.Trim().ToLowerInvariant());
        var expectedBytes = Encoding.ASCII.GetBytes(expectedSignature);

        if (providedBytes.Length != expectedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(providedBytes, expectedBytes))
        {
            _logger.LogWarning("Payment webhook rejected: HMAC signature verification failed. PaymentProvider={PaymentProvider}", ProviderName);
            return Result<VerifiedPaymentWebhookEvent>.Failure(OrdersErrors.InvalidWebhookSignature);
        }

        PaymentWebhookEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<PaymentWebhookEnvelope>(rawPayload, JsonOptions);
        }
        catch (JsonException)
        {
            return Result<VerifiedPaymentWebhookEvent>.Failure(
                new Error("orders.validation", "The payment webhook payload is malformed JSON.", ErrorKind.Validation, "payload"));
        }

        if (envelope is null ||
            string.IsNullOrWhiteSpace(envelope.EventId) ||
            string.IsNullOrWhiteSpace(envelope.EventType) ||
            envelope.OrderId == Guid.Empty ||
            string.IsNullOrWhiteSpace(envelope.PaymentIntentId))
        {
            return Result<VerifiedPaymentWebhookEvent>.Failure(
                new Error("orders.validation", "The payment webhook payload is missing required fields.", ErrorKind.Validation, "payload"));
        }

        return Result<VerifiedPaymentWebhookEvent>.Success(new VerifiedPaymentWebhookEvent(
            ProviderName,
            envelope.EventId.Trim(),
            envelope.EventType.Trim().ToLowerInvariant(),
            envelope.OrderId,
            envelope.PaymentIntentId.Trim(),
            envelope.Amount,
            envelope.Currency,
            envelope.FailureReason,
            envelope.OccurredAt.HasValue
                ? DateTime.SpecifyKind(envelope.OccurredAt.Value, DateTimeKind.Utc)
                : eventTimestamp));
    }

    public static string ComputeSignature(string rawPayload, string timestampHeader, string webhookSecret)
    {
        var key = Encoding.UTF8.GetBytes(webhookSecret);
        var message = Encoding.UTF8.GetBytes($"{timestampHeader}.{rawPayload}");
        var mac = HMACSHA256.HashData(key, message);
        return Convert.ToHexString(mac).ToLowerInvariant();
    }

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private sealed record PaymentWebhookEnvelope(
        string EventId,
        string EventType,
        Guid OrderId,
        string PaymentIntentId,
        decimal? Amount,
        string? Currency,
        string? FailureReason,
        DateTime? OccurredAt);
}
