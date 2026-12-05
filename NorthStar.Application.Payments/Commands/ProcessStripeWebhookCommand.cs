using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Application.Payments.Commands;

public sealed record StripeWebhookResultDto(
    string EventId,
    string EventType,
    Guid? PaymentId,
    Guid? OrderId,
    bool Duplicate,
    bool Processed,
    string? Note = null);

public sealed record ProcessStripeWebhookCommand(
    string RawPayload,
    string? SignatureHeader) : PaymentsRequest<StripeWebhookResultDto>;

public sealed class ProcessStripeWebhookCommandValidator : AbstractValidator<ProcessStripeWebhookCommand>
{
    public ProcessStripeWebhookCommandValidator()
    {
        RuleFor(c => c.RawPayload).NotEmpty();
    }
}

internal sealed class ProcessStripeWebhookCommandHandler(
    IPaymentGateway paymentGateway,
    IProcessedWebhookEventStore processedEvents,
    IPaymentRepository paymentRepository,
    PaymentsCommandExecutor executor,
    TimeProvider timeProvider,
    ILogger<ProcessStripeWebhookCommandHandler> logger,
    IPaymentsOutboxTrigger? outboxTrigger = null)
    : IRequestHandler<ProcessStripeWebhookCommand, Result<StripeWebhookResultDto>>
{
    public async Task<Result<StripeWebhookResultDto>> Handle(
        ProcessStripeWebhookCommand request, CancellationToken cancellationToken)
    {
        // Step 1: Verify cryptographic webhook signature BEFORE touching DB or business state.
        var verified = paymentGateway.VerifyAndParseWebhook(request.RawPayload, request.SignatureHeader);
        if (!verified.IsSuccess)
        {
            logger.LogWarning("Stripe webhook verification failed. ErrorCodes={ErrorCodes}",
                string.Join(",", verified.Errors.Select(e => e.Code)));
            return Result<StripeWebhookResultDto>.Failure(verified.Errors);
        }

        var evt = verified.Value;

        // Step 2: Fast-path idempotency check for already-processed Stripe Event IDs.
        if (await processedEvents.ExistsAsync(evt.Provider, evt.ProviderEventId, cancellationToken))
        {
            logger.LogDebug("Duplicate Stripe webhook ignored. EventId={EventId}, EventType={EventType}",
                evt.ProviderEventId, evt.RawEventType);
            return Result<StripeWebhookResultDto>.Success(new StripeWebhookResultDto(
                evt.ProviderEventId, evt.RawEventType, evt.PaymentId, evt.OrderId,
                Duplicate: true, Processed: false, Note: "Event already processed."));
        }

        // Step 3: Unhandled event types -> acknowledge 200 OK and record as Ignored.
        if (evt.Kind == WebhookEventKind.Unhandled)
        {
            var recorded = await processedEvents.TryRecordAsync(
                evt.Provider, evt.ProviderEventId, evt.RawEventType, evt.PaymentId, evt.OrderId,
                "Ignored", timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

            return Result<StripeWebhookResultDto>.Success(new StripeWebhookResultDto(
                evt.ProviderEventId, evt.RawEventType, evt.PaymentId, evt.OrderId,
                Duplicate: !recorded, Processed: false,
                Note: recorded ? $"Ignored unhandled event type '{evt.RawEventType}'." : "Event already processed."));
        }

        // Step 4: Execute state transition + ProcessedWebhookEvent staging + Outbox staging atomically.
        var txResult = await executor.ExecuteAsync(async ct =>
        {
            var processedAt = timeProvider.GetUtcNow().UtcDateTime;
            var payment = await ResolvePaymentAsync(evt, ct);
            if (payment is null)
            {
                // Do not fail Stripe retries forever for unrelated events (e.g., manual Dashboard test events without our metadata),
                // but do record and report clearly so it's observable in logs.
                logger.LogWarning(
                    "Stripe webhook event {EventId} ({EventType}) did not match any local payment. SessionId={SessionId}, PaymentIntentId={PaymentIntentId}, OrderId={OrderId}",
                    evt.ProviderEventId, evt.RawEventType, evt.ExternalSessionId, evt.ExternalPaymentIntentId, evt.OrderId);

                processedEvents.Stage(evt.Provider, evt.ProviderEventId, evt.RawEventType,
                    evt.PaymentId, evt.OrderId, "Unmatched", processedAt);

                return Result<StripeWebhookResultDto>.Success(new StripeWebhookResultDto(
                    evt.ProviderEventId, evt.RawEventType, evt.PaymentId, evt.OrderId,
                    Duplicate: false, Processed: false, Note: "No matching local payment record found."));
            }

            var transition = ApplyEventToPayment(payment, evt, processedAt);
            if (!transition.IsSuccess)
                return Result<StripeWebhookResultDto>.Failure(transition.Errors);

            var outcome = transition.Value.Processed ? "Processed" : "Ignored";
            processedEvents.Stage(evt.Provider, evt.ProviderEventId, evt.RawEventType,
                payment.Id.Value, payment.OrderId, outcome, processedAt);

            return Result<StripeWebhookResultDto>.Success(new StripeWebhookResultDto(
                evt.ProviderEventId,
                evt.RawEventType,
                payment.Id.Value,
                payment.OrderId,
                Duplicate: false,
                Processed: transition.Value.Processed,
                Note: transition.Value.Note));
        }, cancellationToken);

        if (!txResult.IsSuccess)
        {
            if (txResult.Errors.Any(e => e.Code == PaymentsErrors.DuplicateWebhookEvent.Code))
            {
                return Result<StripeWebhookResultDto>.Success(new StripeWebhookResultDto(
                    evt.ProviderEventId, evt.RawEventType, evt.PaymentId, evt.OrderId,
                    Duplicate: true, Processed: false, Note: "Event already processed."));
            }

            logger.LogWarning(
                "Stripe webhook processing failed. EventId={EventId}, EventType={EventType}, ErrorCodes={ErrorCodes}",
                evt.ProviderEventId, evt.RawEventType, string.Join(",", txResult.Errors.Select(e => e.Code)));
            return txResult;
        }

        // Step 5: Best-effort immediate outbox flush so Orders & Inventory reflect state without polling delay.
        if (txResult.Value.Processed && outboxTrigger is not null)
        {
            await outboxTrigger.FlushBestEffortAsync(cancellationToken);
        }

        logger.LogInformation(
            "Stripe webhook handled. EventId={EventId}, EventType={EventType}, PaymentId={PaymentId}, OrderId={OrderId}, Processed={Processed}, Duplicate={Duplicate}",
            evt.ProviderEventId, evt.RawEventType, txResult.Value.PaymentId, txResult.Value.OrderId,
            txResult.Value.Processed, txResult.Value.Duplicate);

        return txResult;
    }

    private async Task<Payment?> ResolvePaymentAsync(VerifiedWebhookEvent evt, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(evt.ExternalSessionId))
        {
            var bySession = await paymentRepository.GetBySessionIdForUpdateAsync(evt.ExternalSessionId, ct);
            if (bySession is not null) return bySession;
        }

        if (!string.IsNullOrWhiteSpace(evt.ExternalPaymentIntentId))
        {
            var byIntent = await paymentRepository.GetByPaymentIntentIdForUpdateAsync(evt.ExternalPaymentIntentId, ct);
            if (byIntent is not null) return byIntent;
        }

        if (evt.PaymentId.HasValue && evt.PaymentId.Value != Guid.Empty)
        {
            var byId = await paymentRepository.GetByIdForUpdateAsync(PaymentId.From(evt.PaymentId.Value), ct);
            if (byId is not null) return byId;
        }

        if (evt.OrderId.HasValue && evt.OrderId.Value != Guid.Empty)
        {
            var byOrder = await paymentRepository.GetLatestByOrderIdForUpdateAsync(evt.OrderId.Value, ct);
            if (byOrder is not null) return byOrder;
        }

        return null;
    }

    private static Result<(bool Processed, string? Note)> ApplyEventToPayment(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        return evt.Kind switch
        {
            WebhookEventKind.CheckoutSessionCompleted => ApplyCheckoutSessionCompleted(payment, evt, processedAt),
            WebhookEventKind.CheckoutSessionAsyncPaymentSucceeded => ApplyPaymentSucceeded(payment, evt, processedAt),
            WebhookEventKind.CheckoutSessionAsyncPaymentFailed => ApplyPaymentFailed(payment, evt, processedAt),
            WebhookEventKind.CheckoutSessionExpired => ApplySessionExpired(payment, processedAt),
            WebhookEventKind.PaymentIntentPaymentFailed => ApplyPaymentIntentFailed(payment, evt, processedAt),
            WebhookEventKind.ChargeRefunded => ApplyChargeRefunded(payment, evt, processedAt),
            _ => Result<(bool, string?)>.Success((false, $"Ignored event '{evt.RawEventType}'."))
        };
    }

    private static Result<(bool Processed, string? Note)> ApplyCheckoutSessionCompleted(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        // Stripe best practice: gate fulfillment on payment_status; delayed payment methods arrive as "unpaid".
        if (string.Equals(evt.SessionPaymentStatus, "unpaid", StringComparison.OrdinalIgnoreCase))
        {
            var movedToProcessing = payment.MarkProcessing(evt.ExternalPaymentIntentId, processedAt);
            return Result<(bool, string?)>.Success((
                movedToProcessing,
                movedToProcessing
                    ? "Checkout completed with asynchronous payment pending settlement."
                    : "Payment already processing or settled."));
        }

        return ApplyPaymentSucceeded(payment, evt, processedAt);
    }

    private static Result<(bool Processed, string? Note)> ApplyPaymentSucceeded(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<(bool, string?)>.Success((false, "Payment is already settled."));

        if (!TryValidateMoney(evt, payment, out var paidMoney))
            return Result<(bool, string?)>.Failure(PaymentsErrors.PaymentAmountMismatch);

        // Out-of-order late success after cancellation/expiry: keep payment record failed/cancelled/expired
        // or let Orders handle late-payment refund safety net; never silently corrupt terminal states.
        if (payment.Status is PaymentStatus.Cancelled or PaymentStatus.Expired or PaymentStatus.Failed)
        {
            return Result<(bool, string?)>.Success((
                false,
                $"Late payment success arrived after payment entered terminal status '{payment.Status}'."));
        }

        var transitioned = payment.MarkSucceeded(evt.ExternalPaymentIntentId, paidMoney, processedAt);
        return Result<(bool, string?)>.Success((transitioned, transitioned ? "Payment confirmed." : "Payment already confirmed."));
    }

    private static Result<(bool Processed, string? Note)> ApplyPaymentFailed(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<(bool, string?)>.Success((false, "Ignored out-of-order failure for already settled payment."));

        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Asynchronous payment failed at Stripe."
            : evt.FailureReason.Trim();

        var transitioned = payment.MarkFailed(evt.FailureCode, reason, evt.ExternalPaymentIntentId, processedAt);
        return Result<(bool, string?)>.Success((transitioned, transitioned ? "Payment marked failed." : "Payment already closed."));
    }

    private static Result<(bool Processed, string? Note)> ApplySessionExpired(
        Payment payment, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<(bool, string?)>.Success((false, "Ignored out-of-order expiration for already settled payment."));

        if (payment.Status == PaymentStatus.Processing)
            return Result<(bool, string?)>.Success((false, "Ignored expiration while async payment is processing."));

        var transitioned = payment.MarkExpired(processedAt);
        return Result<(bool, string?)>.Success((transitioned, transitioned ? "Checkout session expired." : "Payment already closed."));
    }

    private static Result<(bool Processed, string? Note)> ApplyPaymentIntentFailed(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<(bool, string?)>.Success((false, "Ignored out-of-order failure for already settled payment."));

        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Payment attempt failed at provider."
            : evt.FailureReason.Trim();

        // When a hosted Checkout Session is still active, Stripe allows the customer to retry another card
        // on the same page. Record the attempt telemetry without prematurely failing the order.
        if (payment.IsSessionActive(processedAt))
        {
            var recorded = payment.RecordAttemptFailure(evt.ExternalPaymentIntentId, evt.FailureCode, reason, processedAt);
            return Result<(bool, string?)>.Success((
                false,
                recorded
                    ? "Recorded failed payment attempt while Checkout Session remains open for customer retry."
                    : "Ignored payment attempt failure."));
        }

        var transitioned = payment.MarkFailed(evt.FailureCode, reason, evt.ExternalPaymentIntentId, processedAt);
        return Result<(bool, string?)>.Success((transitioned, transitioned ? "Payment marked failed." : "Payment already closed."));
    }

    private static Result<(bool Processed, string? Note)> ApplyChargeRefunded(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status == PaymentStatus.Refunded)
            return Result<(bool, string?)>.Success((false, "Payment is already refunded."));

        if (payment.Status != PaymentStatus.Succeeded)
            return Result<(bool, string?)>.Success((false, $"Ignored refund event for payment in status '{payment.Status}'."));

        var refundId = string.IsNullOrWhiteSpace(evt.ExternalRefundId)
            ? $"stripe-evt-{evt.ProviderEventId}"
            : evt.ExternalRefundId;
        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Refund confirmed by Stripe webhook."
            : evt.FailureReason.Trim();

        var transitioned = payment.MarkRefunded(refundId, reason, processedAt);
        return Result<(bool, string?)>.Success((transitioned, transitioned ? "Payment marked refunded." : "Payment already refunded."));
    }

    private static bool TryValidateMoney(VerifiedWebhookEvent evt, Payment payment, out Money paidMoney)
    {
        paidMoney = default;
        if (!evt.Amount.HasValue || string.IsNullOrWhiteSpace(evt.Currency))
            return false;

        try
        {
            var currency = Currency.From(evt.Currency);
            paidMoney = Money.From(evt.Amount.Value, currency);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return payment.MatchesPayableAmount(paidMoney);
    }
}
