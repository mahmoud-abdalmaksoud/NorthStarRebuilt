using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Abstractions;

public sealed record CheckoutLineItemRequest(
    string Name,
    string? Description,
    Money UnitAmount,
    int Quantity);

public sealed record CreateCheckoutSessionRequest(
    Guid PaymentId,
    Guid OrderId,
    string OrderNumber,
    string CustomerId,
    Money TotalAmount,
    IReadOnlyList<CheckoutLineItemRequest> LineItems,
    string IdempotencyKey,
    string? CustomerEmail = null,
    DateTime? PreferredExpiresAtUtc = null);

public sealed record CheckoutSessionResult(
    string Provider,
    string SessionId,
    string CheckoutUrl,
    string? PaymentIntentId,
    string Status,
    DateTime? ExpiresAtUtc);

public sealed record GatewayRefundRequest(
    Guid PaymentId,
    Guid OrderId,
    string PaymentIntentId,
    Money Amount,
    string Reason,
    string IdempotencyKey);

public sealed record GatewayRefundResult(
    string Provider,
    string RefundId,
    string Status);

public enum WebhookEventKind
{
    Unhandled = 0,
    CheckoutSessionCompleted = 1,
    CheckoutSessionAsyncPaymentSucceeded = 2,
    CheckoutSessionAsyncPaymentFailed = 3,
    CheckoutSessionExpired = 4,
    PaymentIntentPaymentFailed = 5,
    ChargeRefunded = 6
}

public sealed record VerifiedWebhookEvent(
    string Provider,
    string ProviderEventId,
    string RawEventType,
    WebhookEventKind Kind,
    Guid? PaymentId,
    Guid? OrderId,
    string? ExternalSessionId,
    string? ExternalPaymentIntentId,
    string? ExternalRefundId,
    string? SessionPaymentStatus,
    decimal? Amount,
    string? Currency,
    string? FailureCode,
    string? FailureReason,
    DateTime OccurredAtUtc,
    bool? IsFullRefund = null);

/// <summary>
/// Provider-agnostic payment gateway abstraction isolating Stripe (or future gateways like Paymob)
/// behind the Payments module boundary.
/// </summary>
public interface IPaymentGateway
{
    string ProviderName { get; }

    Task<Result<CheckoutSessionResult>> CreateCheckoutSessionAsync(
        CreateCheckoutSessionRequest request, CancellationToken cancellationToken);

    Task<Result<bool>> ExpireCheckoutSessionAsync(
        string sessionId, CancellationToken cancellationToken);

    Task<Result<GatewayRefundResult>> RefundPaymentAsync(
        GatewayRefundRequest request, CancellationToken cancellationToken);

    Result<VerifiedWebhookEvent> VerifyAndParseWebhook(
        string rawPayload, string? signatureHeader);
}
