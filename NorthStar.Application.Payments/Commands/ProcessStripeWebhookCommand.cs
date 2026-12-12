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
    IPaymentsOutboxTrigger? outboxTrigger = null,
    IPaymentLedgerStore? ledgerStore = null)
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
        LatePaymentRefundRequest? lateRefundRequest = null;

        var txResult = await executor.ExecuteAsync(async ct =>
        {
            lateRefundRequest = null;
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

            var transition = await ApplyEventToPaymentAsync(payment, evt, processedAt, ct);
            if (!transition.IsSuccess)
                return Result<StripeWebhookResultDto>.Failure(transition.Errors);

            lateRefundRequest = transition.Value.LateRefund;
            var outcome = transition.Value.LateRefund is not null
                ? "LatePaymentRefunded"
                : transition.Value.Processed ? "Processed" : "Ignored";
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

        // Step 4b: If a verified payment capture arrived AFTER local cancellation/expiry/failure, immediately trigger
        // an idempotent refund outside the DB transaction so customers are never left charged without an order.
        if (lateRefundRequest is not null)
        {
            await TriggerLatePaymentRefundAsync(lateRefundRequest, cancellationToken);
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

    private sealed record TransitionOutcome(bool Processed, string? Note, LatePaymentRefundRequest? LateRefund = null);
    private sealed record LatePaymentRefundRequest(Guid PaymentId, Guid OrderId, string PaymentIntentId, Money PaidMoney, string Reason);

    private async Task<Result<TransitionOutcome>> ApplyEventToPaymentAsync(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt, CancellationToken ct)
    {
        if (payment.PaymentMethod == PaymentMethod.CashOnDelivery)
        {
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false, "Ignored Stripe webhook for Cash on Delivery payment."));
        }

        return evt.Kind switch
        {
            WebhookEventKind.CheckoutSessionCompleted => await ApplyCheckoutSessionCompletedAsync(payment, evt, processedAt, ct),
            WebhookEventKind.CheckoutSessionAsyncPaymentSucceeded => await ApplyPaymentSucceededAsync(payment, evt, processedAt, ct),
            WebhookEventKind.CheckoutSessionAsyncPaymentFailed => ApplyPaymentFailed(payment, evt, processedAt),
            WebhookEventKind.CheckoutSessionExpired => ApplySessionExpired(payment, processedAt),
            WebhookEventKind.PaymentIntentPaymentFailed => ApplyPaymentIntentFailed(payment, evt, processedAt),
            WebhookEventKind.ChargeRefunded => await ApplyChargeRefundedAsync(payment, evt, processedAt, ct),
            _ => Result<TransitionOutcome>.Success(new TransitionOutcome(false, $"Ignored event '{evt.RawEventType}'."))
        };
    }

    private async Task<Result<TransitionOutcome>> ApplyCheckoutSessionCompletedAsync(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt, CancellationToken ct)
    {
        // Stripe best practice: fail closed on payment_status. Only explicit "paid" fulfills; "unpaid" moves to Processing.
        if (string.Equals(evt.SessionPaymentStatus, "unpaid", StringComparison.OrdinalIgnoreCase))
        {
            var movedToProcessing = payment.MarkProcessing(evt.ExternalPaymentIntentId, processedAt);
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                movedToProcessing,
                movedToProcessing
                    ? "Checkout completed with asynchronous payment pending settlement."
                    : "Payment already processing or settled."));
        }

        if (!string.Equals(evt.SessionPaymentStatus, "paid", StringComparison.OrdinalIgnoreCase))
        {
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false,
                $"Ignored checkout completion with non-paid payment_status '{evt.SessionPaymentStatus ?? "null"}'."));
        }

        return await ApplyPaymentSucceededAsync(payment, evt, processedAt, ct);
    }

    private async Task<Result<TransitionOutcome>> ApplyPaymentSucceededAsync(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt, CancellationToken ct)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
        {
            // Detect duplicate capture on a distinct PaymentIntentId for an already-settled order!
            if (ledgerStore is not null &&
                !string.IsNullOrWhiteSpace(evt.ExternalPaymentIntentId) &&
                !string.Equals(evt.ExternalPaymentIntentId, payment.ExternalPaymentIntentId, StringComparison.Ordinal))
            {
                var dupTxId = $"dup-cap-{evt.ExternalPaymentIntentId}";
                if (!await ledgerStore.TransactionExistsAsync(dupTxId, ct))
                {
                    ledgerStore.StageTransaction(new PaymentTransactionWrite(
                        payment.Id.Value,
                        payment.OrderId,
                        payment.CustomerId,
                        TransactionType: "DuplicateCapture",
                        IsPrimaryPayment: false,
                        Provider: evt.Provider,
                        ProviderTransactionId: dupTxId,
                        Amount: evt.Amount ?? payment.Amount.Amount,
                        Currency: (evt.Currency ?? payment.Currency.Code).ToUpperInvariant(),
                        IsPartialRefund: false,
                        IsExternallyInitiated: true,
                        IsLiveMode: false,
                        Reason: $"Duplicate capture received on alternate PaymentIntent '{evt.ExternalPaymentIntentId}'.",
                        ProviderOccurredAtUtc: processedAt,
                        RecordedAtUtc: processedAt));
                }
            }
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Payment is already settled."));
        }

        if (!TryValidateMoney(evt, payment, out var paidMoney))
            return Result<TransitionOutcome>.Failure(PaymentsErrors.PaymentAmountMismatch);

        // Out-of-order late capture after cancellation/expiry/failure: keep local terminal status, log LateCapture in ledger, AND trigger an automatic refund.
        if (payment.Status is PaymentStatus.Cancelled or PaymentStatus.Expired or PaymentStatus.Failed)
        {
            var paymentIntentId = evt.ExternalPaymentIntentId ?? payment.ExternalPaymentIntentId;
            var reason = $"Late payment capture arrived after payment entered terminal status '{payment.Status}'.";
            if (ledgerStore is not null)
            {
                var lateTxId = $"late-cap-{paymentIntentId ?? evt.ProviderEventId}";
                if (!await ledgerStore.TransactionExistsAsync(lateTxId, ct))
                {
                    ledgerStore.StageTransaction(new PaymentTransactionWrite(
                        payment.Id.Value,
                        payment.OrderId,
                        payment.CustomerId,
                        TransactionType: "LateCapture",
                        IsPrimaryPayment: false,
                        Provider: evt.Provider,
                        ProviderTransactionId: lateTxId,
                        Amount: paidMoney.Amount,
                        Currency: paidMoney.Currency.Code,
                        IsPartialRefund: false,
                        IsExternallyInitiated: true,
                        IsLiveMode: false,
                        Reason: reason,
                        ProviderOccurredAtUtc: processedAt,
                        RecordedAtUtc: processedAt));
                }
            }

            var lateRefund = !string.IsNullOrWhiteSpace(paymentIntentId)
                ? new LatePaymentRefundRequest(payment.Id.Value, payment.OrderId, paymentIntentId, paidMoney, reason)
                : null;

            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false,
                lateRefund is not null
                    ? $"{reason} Automatic refund initiated."
                    : $"{reason} No PaymentIntentId available for automatic refund; manual reconciliation required.",
                lateRefund));
        }

        var transitioned = payment.MarkSucceeded(evt.ExternalPaymentIntentId, paidMoney, processedAt);
        if (transitioned && ledgerStore is not null)
        {
            var captureTxId = !string.IsNullOrWhiteSpace(evt.ExternalPaymentIntentId)
                ? $"cap-{evt.ExternalPaymentIntentId}"
                : $"cap-{evt.ProviderEventId}";
            if (!await ledgerStore.TransactionExistsAsync(captureTxId, ct))
            {
                ledgerStore.StageTransaction(new PaymentTransactionWrite(
                    payment.Id.Value,
                    payment.OrderId,
                    payment.CustomerId,
                    TransactionType: "Capture",
                    IsPrimaryPayment: true,
                    Provider: evt.Provider,
                    ProviderTransactionId: captureTxId,
                    Amount: paidMoney.Amount,
                    Currency: paidMoney.Currency.Code,
                    IsPartialRefund: false,
                    IsExternallyInitiated: false,
                    IsLiveMode: false,
                    Reason: null,
                    ProviderOccurredAtUtc: processedAt,
                    RecordedAtUtc: processedAt));
            }
        }
        return Result<TransitionOutcome>.Success(new TransitionOutcome(
            transitioned, transitioned ? "Payment confirmed." : "Payment already confirmed."));
    }

    private static Result<TransitionOutcome> ApplyPaymentFailed(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Ignored out-of-order failure for already settled payment."));

        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Asynchronous payment failed at Stripe."
            : evt.FailureReason.Trim();

        var transitioned = payment.MarkFailed(evt.FailureCode, reason, evt.ExternalPaymentIntentId, processedAt);
        return Result<TransitionOutcome>.Success(new TransitionOutcome(
            transitioned, transitioned ? "Payment marked failed." : "Payment already closed."));
    }

    private static Result<TransitionOutcome> ApplySessionExpired(
        Payment payment, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Ignored out-of-order expiration for already settled payment."));

        if (payment.Status == PaymentStatus.Processing)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Ignored expiration while async payment is processing."));

        var transitioned = payment.MarkExpired(processedAt);
        return Result<TransitionOutcome>.Success(new TransitionOutcome(
            transitioned, transitioned ? "Checkout session expired." : "Payment already closed."));
    }

    private static Result<TransitionOutcome> ApplyPaymentIntentFailed(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt)
    {
        if (payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Ignored out-of-order failure for already settled payment."));

        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Payment attempt failed at provider."
            : evt.FailureReason.Trim();

        // When a hosted Checkout Session is still active, Stripe allows the customer to retry another card
        // on the same page. Record the attempt telemetry without prematurely failing the order.
        if (payment.IsSessionActive(processedAt))
        {
            var recorded = payment.RecordAttemptFailure(evt.ExternalPaymentIntentId, evt.FailureCode, reason, processedAt);
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false,
                recorded
                    ? "Recorded failed payment attempt while Checkout Session remains open for customer retry."
                    : "Ignored payment attempt failure."));
        }

        var transitioned = payment.MarkFailed(evt.FailureCode, reason, evt.ExternalPaymentIntentId, processedAt);
        return Result<TransitionOutcome>.Success(new TransitionOutcome(
            transitioned, transitioned ? "Payment marked failed." : "Payment already closed."));
    }

    private async Task<Result<TransitionOutcome>> ApplyChargeRefundedAsync(
        Payment payment, VerifiedWebhookEvent evt, DateTime processedAt, CancellationToken ct)
    {
        var refundId = string.IsNullOrWhiteSpace(evt.ExternalRefundId)
            ? $"stripe-evt-{evt.ProviderEventId}"
            : evt.ExternalRefundId;
        var reason = string.IsNullOrWhiteSpace(evt.FailureReason)
            ? "Refund confirmed by Stripe webhook."
            : evt.FailureReason.Trim();
        var isPartial = evt.IsFullRefund == false ||
                        (evt.Amount.HasValue && evt.Amount.Value < payment.Amount.Amount);
        var isPrimaryIntent = string.IsNullOrWhiteSpace(evt.ExternalPaymentIntentId) ||
                              string.IsNullOrWhiteSpace(payment.ExternalPaymentIntentId) ||
                              string.Equals(evt.ExternalPaymentIntentId, payment.ExternalPaymentIntentId, StringComparison.Ordinal);

        // Record EVERY confirmed refund (full, partial, external, or late-capture refund) in the payment ledger idempotently!
        if (ledgerStore is not null)
        {
            var refundTxId = $"ref-{refundId}";
            if (!await ledgerStore.TransactionExistsAsync(refundTxId, ct))
            {
                var isLocalOp = await ledgerStore.HasLocalRefundOperationForRefundIdAsync(refundId, ct);
                ledgerStore.StageTransaction(new PaymentTransactionWrite(
                    payment.Id.Value,
                    payment.OrderId,
                    payment.CustomerId,
                    TransactionType: "Refund",
                    IsPrimaryPayment: isPrimaryIntent && payment.Status is PaymentStatus.Succeeded or PaymentStatus.Refunded,
                    Provider: evt.Provider,
                    ProviderTransactionId: refundTxId,
                    Amount: evt.Amount.HasValue && evt.Amount.Value > 0m ? evt.Amount.Value : payment.Amount.Amount,
                    Currency: (evt.Currency ?? payment.Currency.Code).ToUpperInvariant(),
                    IsPartialRefund: isPartial,
                    IsExternallyInitiated: !isLocalOp,
                    IsLiveMode: false,
                    Reason: reason,
                    ProviderOccurredAtUtc: processedAt,
                    RecordedAtUtc: processedAt));
            }
        }

        // Refunding a duplicate/late charge MUST NOT transition the primary payment/order to Refunded!
        if (!isPrimaryIntent)
        {
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false,
                "Recorded refund for non-primary/duplicate payment intent without altering primary order status."));
        }

        if (payment.Status == PaymentStatus.Refunded)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, "Payment is already refunded."));

        if (payment.Status != PaymentStatus.Succeeded)
            return Result<TransitionOutcome>.Success(new TransitionOutcome(false, $"Ignored refund event for payment in status '{payment.Status}'."));

        // Do not mark the entire Payment/Order as fully Refunded on a partial refund (still recorded in ledger above!).
        if (isPartial)
        {
            return Result<TransitionOutcome>.Success(new TransitionOutcome(
                false,
                "Partial refund recorded in ledger; payment and order remain active until fully refunded."));
        }

        var transitioned = payment.MarkRefunded(refundId, reason, processedAt);
        return Result<TransitionOutcome>.Success(new TransitionOutcome(
            transitioned, transitioned ? "Payment marked refunded." : "Payment already refunded."));
    }

    private async Task TriggerLatePaymentRefundAsync(LatePaymentRefundRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var refundResult = await paymentGateway.RefundPaymentAsync(
                new GatewayRefundRequest(
                    request.PaymentId,
                    request.OrderId,
                    request.PaymentIntentId,
                    request.PaidMoney,
                    request.Reason,
                    $"late-refund-{request.PaymentId:N}"),
                cancellationToken);

            if (!refundResult.IsSuccess)
            {
                logger.LogCritical(
                    "Automatic late-payment refund FAILED for payment {PaymentId}, order {OrderId}, PaymentIntent {PaymentIntentId}: {Errors}",
                    request.PaymentId, request.OrderId, request.PaymentIntentId,
                    string.Join("; ", refundResult.Errors.Select(e => e.Code)));
            }
            else
            {
                logger.LogWarning(
                    "Automatic late-payment refund succeeded for payment {PaymentId}, order {OrderId}, RefundId={RefundId}.",
                    request.PaymentId, request.OrderId, refundResult.Value.RefundId);
            }
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Automatic late-payment refund threw an exception for payment {PaymentId}, order {OrderId}, PaymentIntent {PaymentIntentId}.",
                request.PaymentId, request.OrderId, request.PaymentIntentId);
        }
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
