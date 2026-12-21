using NorthStar.Domain.Payments.Common;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.Events;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Domain.Payments;

/// <summary>
/// Aggregate root owning the payment lifecycle, provider session/intent references,
/// failure telemetry, and strictly enforced state transitions.
/// </summary>
public sealed class Payment : PaymentsAggregateRoot
{
    public const int OrderNumberMaxLength = 40;
    public const int CustomerIdMaxLength = 128;
    public const int ProviderMaxLength = 64;
    public const int ExternalIdMaxLength = 128;
    public const int CheckoutUrlMaxLength = 2048;
    public const int FailureCodeMaxLength = 128;
    public const int ReasonMaxLength = 500;
    public const string CashOnDeliveryProvider = "cash_on_delivery";

    public const string AmountFieldName = nameof(_amount);

    private decimal _amount;

    private Payment()
    {
        OrderNumber = null!;
        CustomerId = null!;
        Provider = null!;
    }

    private Payment(
        PaymentId id,
        Guid orderId,
        string orderNumber,
        string customerId,
        string provider,
        Money amount,
        DateTime utcNow,
        PaymentMethod paymentMethod = PaymentMethod.Stripe)
    {
        var validatedId = PaymentId.From(id.Value);
        if (orderId == Guid.Empty)
            throw new ArgumentException("OrderId cannot be empty.", nameof(orderId));
        if (!Enum.IsDefined(paymentMethod))
            throw new ArgumentOutOfRangeException(nameof(paymentMethod), "Unsupported payment method.");

        var validatedOrderNumber = ValidateRequiredText(orderNumber, OrderNumberMaxLength, nameof(orderNumber));
        var validatedCustomerId = ValidateRequiredText(customerId, CustomerIdMaxLength, nameof(customerId));
        var validatedProvider = ValidateRequiredText(provider, ProviderMaxLength, nameof(provider)).ToLowerInvariant();
        var validatedMoney = Money.From(amount.Amount, amount.Currency);
        if (validatedMoney.Amount <= 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), "Payment amount must be greater than zero.");

        var normalizedNow = EnsureUtc(utcNow);

        Id = validatedId;
        OrderId = orderId;
        OrderNumber = validatedOrderNumber;
        CustomerId = validatedCustomerId;
        Provider = validatedProvider;
        PaymentMethod = paymentMethod;
        Status = PaymentStatus.Pending;
        Currency = validatedMoney.Currency;
        _amount = validatedMoney.Amount;
        CreatedAt = normalizedNow;

        RaiseDomainEvent(new PaymentInitiatedDomainEvent(
            Id, OrderId, OrderNumber, CustomerId, Provider, validatedMoney, normalizedNow));
    }

    public PaymentId Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string OrderNumber { get; private set; }
    public string CustomerId { get; private set; }
    public string Provider { get; private set; }
    public PaymentMethod PaymentMethod { get; private set; }
    public PaymentStatus Status { get; private set; }
    public Currency Currency { get; private set; }

    public string? ExternalSessionId { get; private set; }
    public string? ExternalPaymentIntentId { get; private set; }
    public string? ExternalRefundId { get; private set; }
    public string? CheckoutUrl { get; private set; }

    public string? FailureCode { get; private set; }
    public string? FailureReason { get; private set; }
    public int FailureCount { get; private set; }

    public DateTime? ExpiresAt { get; private set; }
    public DateTime? CompletedAt { get; private set; }
    public DateTime? FailedAt { get; private set; }
    public DateTime? ExpiredAt { get; private set; }
    public DateTime? CancelledAt { get; private set; }
    public DateTime? RefundedAt { get; private set; }

    public Money Amount => Money.From(_amount, Currency);

    /// <summary>
    /// Canonical provider reference exposed to Orders (Checkout Session ID when available, else PaymentIntent ID or PaymentId).
    /// </summary>
    public string PaymentReference => ExternalSessionId ?? ExternalPaymentIntentId ?? Id.Value.ToString("N");

    public static Payment Create(
        PaymentId id,
        Guid orderId,
        string orderNumber,
        string customerId,
        string provider,
        Money amount,
        DateTime utcNow,
        PaymentMethod paymentMethod = PaymentMethod.Stripe) =>
        new(id, orderId, orderNumber, customerId, provider, amount, utcNow, paymentMethod);

    public bool IsSessionActive(DateTime utcNow)
    {
        if (PaymentMethod == PaymentMethod.CashOnDelivery)
            return false;

        var normalizedNow = EnsureUtc(utcNow);
        return Status == PaymentStatus.Pending &&
               !string.IsNullOrWhiteSpace(ExternalSessionId) &&
               !string.IsNullOrWhiteSpace(CheckoutUrl) &&
               (!ExpiresAt.HasValue || ExpiresAt.Value > normalizedNow);
    }

    public bool MatchesPayableAmount(Money paidAmount)
    {
        var validated = Money.From(paidAmount.Amount, paidAmount.Currency);
        return validated.Currency == Currency && validated.Amount == Amount.Amount;
    }

    public void AttachCheckoutSession(
        string sessionId,
        string checkoutUrl,
        DateTime? expiresAt,
        string? paymentIntentId,
        DateTime utcNow)
    {
        if (PaymentMethod == PaymentMethod.CashOnDelivery)
            throw new InvalidOperationException("Cannot attach an online checkout session to a Cash on Delivery payment.");

        EnsureStatus(PaymentStatus.Pending, "attach a checkout session");

        var normalizedSessionId = ValidateRequiredText(sessionId, ExternalIdMaxLength, nameof(sessionId));
        var normalizedUrl = ValidateRequiredText(checkoutUrl, CheckoutUrlMaxLength, nameof(checkoutUrl));
        var normalizedIntentId = ValidateOptionalText(paymentIntentId, ExternalIdMaxLength, nameof(paymentIntentId));
        var normalizedNow = EnsureUtc(utcNow);

        if (ExternalSessionId is not null && !string.Equals(ExternalSessionId, normalizedSessionId, StringComparison.Ordinal))
            throw new InvalidOperationException("A different checkout session is already attached to this payment.");

        if (expiresAt.HasValue)
        {
            var normalizedExpiry = EnsureUtc(expiresAt.Value);
            if (normalizedExpiry <= CreatedAt)
                throw new ArgumentOutOfRangeException(nameof(expiresAt), "Session expiration must be later than payment creation time.");
            ExpiresAt = normalizedExpiry;
        }

        ExternalSessionId = normalizedSessionId;
        CheckoutUrl = normalizedUrl;
        if (normalizedIntentId is not null)
            ExternalPaymentIntentId = normalizedIntentId;

        Touch(normalizedNow);
    }

    /// <summary>
    /// Records a failed payment attempt (for example, a declined card inside an open Stripe Checkout Session)
    /// without permanently closing an active hosted checkout session so the customer can retry.
    /// Returns false if the payment is already in a terminal state (out-of-order event).
    /// </summary>
    public bool RecordAttemptFailure(
        string? paymentIntentId,
        string? failureCode,
        string failureReason,
        DateTime utcNow)
    {
        if (Status is PaymentStatus.Succeeded or PaymentStatus.Refunded or PaymentStatus.Cancelled or PaymentStatus.Expired)
            return false;

        var normalizedIntentId = ValidateOptionalText(paymentIntentId, ExternalIdMaxLength, nameof(paymentIntentId));
        var normalizedCode = ValidateOptionalText(failureCode, FailureCodeMaxLength, nameof(failureCode));
        var normalizedReason = TruncateReason(ValidateRequiredText(failureReason, int.MaxValue, nameof(failureReason)));
        var normalizedNow = EnsureUtc(utcNow);

        if (normalizedIntentId is not null && ExternalPaymentIntentId is null)
            ExternalPaymentIntentId = normalizedIntentId;

        FailureCode = normalizedCode;
        FailureReason = normalizedReason;
        FailureCount++;
        FailedAt = normalizedNow;
        Touch(normalizedNow);
        return true;
    }

    /// <summary>
    /// Marks a payment as Processing when Checkout completes with a delayed/asynchronous payment method
    /// (session.payment_status == "unpaid"). Returns false if already Processing or Succeeded.
    /// </summary>
    public bool MarkProcessing(string? paymentIntentId, DateTime utcNow)
    {
        if (Status is PaymentStatus.Processing or PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return false;

        EnsureStatus(PaymentStatus.Pending, "mark payment as processing");

        var normalizedIntentId = ValidateOptionalText(paymentIntentId, ExternalIdMaxLength, nameof(paymentIntentId));
        var normalizedNow = EnsureUtc(utcNow);

        if (normalizedIntentId is not null)
            ExternalPaymentIntentId = normalizedIntentId;

        Status = PaymentStatus.Processing;
        Touch(normalizedNow);
        return true;
    }

    /// <summary>
    /// Authoritatively marks payment as Succeeded after verified provider webhook confirmation.
    /// Validates paid amount and currency against server-side expected total.
    /// Returns false if already Succeeded (idempotent).
    /// </summary>
    public bool MarkSucceeded(string? paymentIntentId, Money paidAmount, DateTime utcNow)
    {
        if (Status == PaymentStatus.Succeeded)
            return false;

        if (Status is not (PaymentStatus.Pending or PaymentStatus.Processing))
            throw new InvalidOperationException(
                $"Cannot mark payment as succeeded from status '{Status}'.");

        var validatedPaid = Money.From(paidAmount.Amount, paidAmount.Currency);
        if (!MatchesPayableAmount(validatedPaid))
            throw new InvalidOperationException(
                $"Confirmed payment amount '{validatedPaid}' does not match expected payment amount '{Amount}'.");

        var normalizedIntentId = ValidateOptionalText(paymentIntentId, ExternalIdMaxLength, nameof(paymentIntentId));
        var normalizedNow = EnsureUtc(utcNow);

        if (normalizedIntentId is not null)
            ExternalPaymentIntentId = normalizedIntentId;

        Status = PaymentStatus.Succeeded;
        FailureCode = null;
        FailureReason = null;
        CompletedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new PaymentSucceededDomainEvent(
            Id,
            OrderId,
            OrderNumber,
            CustomerId,
            Provider,
            PaymentReference,
            ExternalSessionId,
            ExternalPaymentIntentId,
            Amount,
            normalizedNow));

        return true;
    }

    public bool MarkFailed(string? failureCode, string reason, string? paymentIntentId, DateTime utcNow)
    {
        if (Status == PaymentStatus.Failed)
            return false;

        if (Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            throw new InvalidOperationException(
                $"Cannot mark payment as failed from terminal status '{Status}'.");

        if (Status is PaymentStatus.Cancelled or PaymentStatus.Expired)
            return false;

        var normalizedCode = ValidateOptionalText(failureCode, FailureCodeMaxLength, nameof(failureCode));
        var normalizedReason = TruncateReason(ValidateRequiredText(reason, int.MaxValue, nameof(reason)));
        var normalizedIntentId = ValidateOptionalText(paymentIntentId, ExternalIdMaxLength, nameof(paymentIntentId));
        var normalizedNow = EnsureUtc(utcNow);

        if (normalizedIntentId is not null)
            ExternalPaymentIntentId = normalizedIntentId;

        Status = PaymentStatus.Failed;
        FailureCode = normalizedCode;
        FailureReason = normalizedReason;
        FailureCount++;
        FailedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new PaymentFailedDomainEvent(
            Id, OrderId, OrderNumber, CustomerId, Provider,
            ExternalSessionId, ExternalPaymentIntentId, normalizedCode, normalizedReason, normalizedNow));

        return true;
    }

    public bool MarkExpired(DateTime utcNow)
    {
        if (Status == PaymentStatus.Expired)
            return false;

        if (Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            throw new InvalidOperationException(
                $"Cannot mark payment as expired from terminal status '{Status}'.");

        if (Status is PaymentStatus.Cancelled or PaymentStatus.Failed)
            return false;

        EnsureStatus(PaymentStatus.Pending, "mark payment as expired");

        var normalizedNow = EnsureUtc(utcNow);
        Status = PaymentStatus.Expired;
        ExpiredAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new PaymentExpiredDomainEvent(
            Id, OrderId, OrderNumber, CustomerId, Provider, ExternalSessionId, normalizedNow));

        return true;
    }

    public bool MarkCancelled(string reason, DateTime utcNow)
    {
        if (Status == PaymentStatus.Cancelled)
            return false;

        if (Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            throw new InvalidOperationException(
                $"Cannot cancel payment from terminal status '{Status}'.");

        if (Status is PaymentStatus.Expired or PaymentStatus.Failed)
            return false;

        EnsureStatus(PaymentStatus.Pending, "cancel payment");

        var normalizedReason = TruncateReason(ValidateRequiredText(reason, int.MaxValue, nameof(reason)));
        var normalizedNow = EnsureUtc(utcNow);

        Status = PaymentStatus.Cancelled;
        FailureReason = normalizedReason;
        CancelledAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new PaymentCancelledDomainEvent(
            Id, OrderId, OrderNumber, CustomerId, Provider, ExternalSessionId, normalizedReason, normalizedNow));

        return true;
    }

    public bool MarkRefunded(string refundId, string reason, DateTime utcNow)
    {
        if (Status == PaymentStatus.Refunded)
            return false;

        EnsureStatus(PaymentStatus.Succeeded, "refund payment");

        var normalizedRefundId = ValidateRequiredText(refundId, ExternalIdMaxLength, nameof(refundId));
        var normalizedReason = TruncateReason(ValidateRequiredText(reason, int.MaxValue, nameof(reason)));
        var normalizedNow = EnsureUtc(utcNow);

        ExternalRefundId = normalizedRefundId;
        Status = PaymentStatus.Refunded;
        RefundedAt = normalizedNow;
        Touch(normalizedNow);

        RaiseDomainEvent(new PaymentRefundedDomainEvent(
            Id, OrderId, OrderNumber, CustomerId, Provider,
            ExternalPaymentIntentId, normalizedRefundId, Amount, normalizedReason, normalizedNow));

        return true;
    }

    private void EnsureStatus(PaymentStatus required, string operation)
    {
        if (Status != required)
            throw new InvalidOperationException(
                $"Cannot {operation} for a payment in status '{Status}'. Expected status '{required}'.");
    }

    private static string TruncateReason(string reason) =>
        reason.Length > ReasonMaxLength ? reason[..ReasonMaxLength] : reason;
}
