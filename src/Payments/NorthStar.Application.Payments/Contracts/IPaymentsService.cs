using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments.Enums;

namespace NorthStar.Application.Payments.Contracts;

public sealed record InitiatedCheckoutPaymentDto(
    Guid PaymentId,
    Guid OrderId,
    string Provider,
    string PaymentReference,
    string SessionId,
    string CheckoutUrl,
    string? PaymentIntentId,
    string Status,
    decimal Amount,
    string Currency,
    DateTime? ExpiresAtUtc,
    PaymentMethod PaymentMethod = PaymentMethod.Stripe);

public sealed record CashOnDeliveryPaymentDto(
    Guid PaymentId,
    Guid OrderId,
    string Provider,
    PaymentMethod PaymentMethod,
    string PaymentReference,
    string Status,
    decimal Amount,
    string Currency);

public sealed record ConfirmCashOnDeliveryPaymentRequest(
    Guid OrderId,
    decimal Amount,
    string Currency,
    string ActorId,
    string? Notes = null);

public sealed record ConfirmedCashOnDeliveryPaymentDto(
    Guid PaymentId,
    Guid OrderId,
    string Provider,
    PaymentMethod PaymentMethod,
    string PaymentReference,
    string Status,
    decimal Amount,
    string Currency,
    DateTime CompletedAtUtc);

public sealed record RefundOrderPaymentRequest(
    Guid OrderId,
    string? PaymentReference,
    decimal Amount,
    string Currency,
    string Reason,
    string IdempotencyKey);

public sealed record RefundedOrderPaymentDto(
    Guid PaymentId,
    string Provider,
    string RefundId,
    string Status);

/// <summary>
/// Cross-module contract allowing Checkout/Orders to initiate, cancel, and refund payments
/// through the Payments module without referencing Stripe SDK types.
/// </summary>
public interface IPaymentsService
{
    string ActiveProviderName { get; }

    Task<Result<InitiatedCheckoutPaymentDto>> InitiateCheckoutPaymentAsync(
        OrderPaymentSnapshot orderSnapshot,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<Result<CashOnDeliveryPaymentDto>> CreateCashOnDeliveryPaymentAsync(
        OrderPaymentSnapshot orderSnapshot,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<Result<ConfirmedCashOnDeliveryPaymentDto>> ConfirmCashOnDeliveryPaymentAsync(
        ConfirmCashOnDeliveryPaymentRequest request,
        CancellationToken cancellationToken);

    Task<Result<bool>> CancelOrderPaymentAsync(
        Guid orderId,
        string? paymentReference,
        string reason,
        CancellationToken cancellationToken);

    Task<Result<RefundedOrderPaymentDto>> RefundOrderPaymentAsync(
        RefundOrderPaymentRequest request,
        CancellationToken cancellationToken);
}
