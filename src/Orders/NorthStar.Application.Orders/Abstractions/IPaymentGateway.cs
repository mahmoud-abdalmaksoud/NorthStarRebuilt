using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Abstractions;

public sealed record CreatePaymentIntentRequest(
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    Money Amount,
    string IdempotencyKey,
    OrderPaymentSnapshot? OrderSnapshot = null);

public sealed record PaymentIntentResult(
    string Provider,
    string PaymentIntentId,
    string? ClientSecret,
    string Status,
    string? CheckoutUrl = null,
    string? SessionId = null,
    DateTime? ExpiresAtUtc = null);

public sealed record RefundPaymentRequest(
    Guid OrderId,
    string PaymentIntentId,
    Money Amount,
    string Reason,
    string IdempotencyKey);

public sealed record RefundPaymentResult(
    string Provider,
    string RefundId,
    string Status);

public static class PaymentWebhookEventTypes
{
    public const string PaymentSucceeded = "payment.succeeded";
    public const string PaymentFailed = "payment.failed";
    public const string PaymentRefunded = "payment.refunded";
}

public sealed record VerifiedPaymentWebhookEvent(
    string Provider,
    string ProviderEventId,
    string EventType,
    Guid OrderId,
    string PaymentIntentId,
    decimal? Amount,
    string? Currency,
    string? FailureReason,
    DateTime OccurredAt);

/// <summary>
/// Payment provider abstraction keeping Orders decoupled from provider SDKs and ready for a dedicated Payments module.
/// Payment confirmation must always rely on server-side verified provider events rather than frontend redirects.
/// </summary>
public interface IPaymentGateway
{
    string ProviderName { get; }

    Task<Result<PaymentIntentResult>> CreatePaymentIntentAsync(
        CreatePaymentIntentRequest request, CancellationToken cancellationToken);

    Task<Result<bool>> CancelPaymentIntentAsync(
        string paymentIntentId, CancellationToken cancellationToken);

    Task<Result<bool>> CancelPaymentIntentAsync(
        Guid orderId, string paymentIntentId, CancellationToken cancellationToken) =>
        CancelPaymentIntentAsync(paymentIntentId, cancellationToken);

    Task<Result<RefundPaymentResult>> RefundAsync(
        RefundPaymentRequest request, CancellationToken cancellationToken);

    Result<VerifiedPaymentWebhookEvent> VerifyWebhook(
        string rawPayload, string? signatureHeader, string? timestampHeader, DateTime utcNow);
}
