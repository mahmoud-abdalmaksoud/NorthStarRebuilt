using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.Commands;

public sealed record PaymentWebhookResultDto(
    string EventId,
    string EventType,
    Guid? OrderId,
    bool Duplicate,
    bool Processed,
    string? Note = null);

public sealed record ProcessPaymentWebhookCommand(
    string RawPayload,
    string? SignatureHeader,
    string? TimestampHeader) : OrdersRequest<PaymentWebhookResultDto>;

public sealed class ProcessPaymentWebhookCommandValidator : AbstractValidator<ProcessPaymentWebhookCommand>
{
    public ProcessPaymentWebhookCommandValidator()
    {
        RuleFor(c => c.RawPayload).NotEmpty();
    }
}

internal sealed class ProcessPaymentWebhookCommandHandler(
    IPaymentGateway paymentGateway,
    IProcessedPaymentEventStore processedEvents,
    IOrderReadRepository orderReadRepository,
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    IInventoryReservationService inventoryReservations,
    TimeProvider timeProvider,
    ILogger<ProcessPaymentWebhookCommandHandler> logger)
    : IRequestHandler<ProcessPaymentWebhookCommand, Result<PaymentWebhookResultDto>>
{
    private const string SystemActor = "system:payments-webhook";

    public async Task<Result<PaymentWebhookResultDto>> Handle(
        ProcessPaymentWebhookCommand request, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Step 1: Strictly verify server-side provider signature and timestamp (never trust frontend redirects).
        var verification = paymentGateway.VerifyWebhook(
            request.RawPayload, request.SignatureHeader, request.TimestampHeader, now);
        if (!verification.IsSuccess)
        {
            logger.LogWarning("Payment webhook verification failed. ErrorCodes={ErrorCodes}",
                string.Join(",", verification.Errors.Select(e => e.Code)));
            return Result<PaymentWebhookResultDto>.Failure(verification.Errors);
        }

        var webhookEvent = verification.Value;

        // Step 2: Deduplicate provider webhook events to prevent duplicate processing.
        if (await processedEvents.ExistsAsync(webhookEvent.Provider, webhookEvent.ProviderEventId, cancellationToken))
        {
            logger.LogDebug("Duplicate payment webhook ignored. Provider={PaymentProvider}, EventId={EventId}, EventType={EventType}, OrderId={OrderId}",
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId);
            return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
                webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId, Duplicate: true, Processed: false,
                Note: "Event already processed."));
        }

        // Step 3: Route by verified event type. Each branch records deduplication atomically with its state transition.
        var webhookResult = webhookEvent.EventType switch
        {
            PaymentWebhookEventTypes.PaymentSucceeded => await HandlePaymentSucceededAsync(webhookEvent, cancellationToken),
            PaymentWebhookEventTypes.PaymentFailed => await HandlePaymentFailedAsync(webhookEvent, cancellationToken),
            PaymentWebhookEventTypes.PaymentRefunded => await HandlePaymentRefundedAsync(webhookEvent, cancellationToken),
            _ => await HandleUnsupportedEventAsync(webhookEvent, cancellationToken)
        };

        if (webhookResult.IsSuccess)
        {
            logger.LogInformation(
                "Payment webhook processed. Provider={PaymentProvider}, EventId={EventId}, EventType={EventType}, OrderId={OrderId}, Processed={Processed}, Duplicate={Duplicate}",
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId,
                webhookResult.Value.Processed, webhookResult.Value.Duplicate);
        }
        else
        {
            logger.LogWarning(
                "Payment webhook processing failed. Provider={PaymentProvider}, EventId={EventId}, EventType={EventType}, OrderId={OrderId}, ErrorCodes={ErrorCodes}",
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId,
                string.Join(",", webhookResult.Errors.Select(e => e.Code)));
        }

        return webhookResult;
    }

    private async Task<Result<PaymentWebhookResultDto>> HandleUnsupportedEventAsync(
        VerifiedPaymentWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        await processedEvents.TryRecordAsync(
            webhookEvent.Provider,
            webhookEvent.ProviderEventId,
            webhookEvent.EventType,
            webhookEvent.OrderId,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);

        return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
            webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId, Duplicate: false, Processed: false,
            Note: $"Ignored unsupported event type '{webhookEvent.EventType}'."));
    }

    private async Task<Result<PaymentWebhookResultDto>> HandlePaymentSucceededAsync(
        VerifiedPaymentWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        var orderSnapshot = await orderReadRepository.GetByIdAsync(webhookEvent.OrderId, cancellationToken);
        if (orderSnapshot is null)
            return Result<PaymentWebhookResultDto>.Failure(OrdersErrors.OrderNotFound);

        // Already paid, further along, or already refunded -> idempotent success (never trigger duplicate refund).
        if (orderSnapshot.Status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Refunded)
        {
            await processedEvents.TryRecordAsync(
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id,
                timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

            return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
                webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id, Duplicate: true, Processed: false,
                Note: orderSnapshot.Status == OrderStatus.Refunded ? "Order is already refunded." : "Order is already paid."));
        }

        if (!string.IsNullOrWhiteSpace(orderSnapshot.PaymentIntentId) &&
            !string.Equals(orderSnapshot.PaymentIntentId, webhookEvent.PaymentIntentId, StringComparison.Ordinal))
        {
            return Result<PaymentWebhookResultDto>.Failure(OrdersErrors.PaymentIntentMismatch);
        }

        // Strictly verify confirmed amount and currency against the authoritative order total.
        if (!TryValidatePaidMoney(webhookEvent, orderSnapshot, out var paidMoney))
            return Result<PaymentWebhookResultDto>.Failure(OrdersErrors.PaymentAmountMismatch);

        // Late payment arriving after order cancellation / failure -> trigger automatic refund so stock is never oversold.
        if (orderSnapshot.Status != OrderStatus.PendingPayment)
        {
            await TriggerLatePaymentRefundAsync(orderSnapshot, webhookEvent.PaymentIntentId,
                $"Payment succeeded after order entered status '{orderSnapshot.Status}'.", cancellationToken);

            await processedEvents.TryRecordAsync(
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id,
                timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

            return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
                webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id, Duplicate: false, Processed: true,
                Note: "Late payment arrived for non-pending order; automatic refund initiated."));
        }

        // Fulfill inventory reservation before marking order Paid.
        var inventoryFulfilled = await EnsureInventoryFulfilledAsync(orderSnapshot, cancellationToken);
        if (!inventoryFulfilled)
        {
            await TriggerLatePaymentRefundAsync(orderSnapshot, webhookEvent.PaymentIntentId,
                "Inventory reservation expired and replacement stock was unavailable.", cancellationToken);

            var cancelResult = await executor.ExecuteAsync(async ct =>
            {
                var processedAt = timeProvider.GetUtcNow().UtcDateTime;
                var order = await orderRepository.GetForUpdateAsync(OrderId.From(orderSnapshot.Id), ct);
                if (order is not null && order.Status == OrderStatus.PendingPayment)
                    order.Cancel("Payment arrived after reservation expiration and stock was unavailable; refund initiated.", processedAt);

                processedEvents.Stage(webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id, processedAt);
                return Result<bool>.Success(true);
            }, cancellationToken);

            if (!cancelResult.IsSuccess && IsDuplicatePaymentEvent(cancelResult.Errors))
                return DuplicateResult(webhookEvent);

            return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
                webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id, Duplicate: false, Processed: true,
                Note: "Reservation expired with insufficient stock; order cancelled and automatic refund initiated."));
        }

        var paidResult = await executor.ExecuteAsync(async ct =>
        {
            var processedAt = timeProvider.GetUtcNow().UtcDateTime;
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(orderSnapshot.Id), ct);
            if (order is null)
                return Result<PaidTransitionOutcome>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Refunded)
            {
                processedEvents.Stage(webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, order.Id.Value, processedAt);
                return Result<PaidTransitionOutcome>.Success(PaidTransitionOutcome.AlreadyPaid);
            }

            if (order.Status != OrderStatus.PendingPayment)
                return Result<PaidTransitionOutcome>.Success(PaidTransitionOutcome.ConcurrentlyClosed);

            if (!order.MatchesPayableAmount(paidMoney))
                return Result<PaidTransitionOutcome>.Failure(OrdersErrors.PaymentAmountMismatch);

            order.MarkAsPaid(webhookEvent.PaymentIntentId, paidMoney, processedAt);
            processedEvents.Stage(webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, order.Id.Value, processedAt);
            return Result<PaidTransitionOutcome>.Success(PaidTransitionOutcome.MarkedPaid);
        }, cancellationToken);

        if (!paidResult.IsSuccess)
        {
            return IsDuplicatePaymentEvent(paidResult.Errors)
                ? DuplicateResult(webhookEvent)
                : Result<PaymentWebhookResultDto>.Failure(paidResult.Errors);
        }

        if (paidResult.Value == PaidTransitionOutcome.ConcurrentlyClosed)
        {
            logger.LogCritical(
                "Order {OrderId} transitioned out of PendingPayment concurrently after inventory fulfillment for PaymentIntent {PaymentIntentId}. Initiating automatic refund and flagging inventory reconciliation.",
                orderSnapshot.Id, webhookEvent.PaymentIntentId);

            await TriggerLatePaymentRefundAsync(orderSnapshot, webhookEvent.PaymentIntentId,
                "Order closed concurrently during payment confirmation.", cancellationToken);

            await processedEvents.TryRecordAsync(
                webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id,
                timeProvider.GetUtcNow().UtcDateTime, cancellationToken);

            return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
                webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id, Duplicate: false, Processed: true,
                Note: "Order closed concurrently during payment confirmation; automatic refund initiated."));
        }

        var markedPaid = paidResult.Value == PaidTransitionOutcome.MarkedPaid;
        return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
            webhookEvent.ProviderEventId, webhookEvent.EventType, orderSnapshot.Id,
            Duplicate: !markedPaid, Processed: markedPaid,
            Note: markedPaid ? null : "Order is already paid."));
    }

    private async Task<Result<PaymentWebhookResultDto>> HandlePaymentFailedAsync(
        VerifiedPaymentWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        Guid? reservationToRelease = null;
        var reason = string.IsNullOrWhiteSpace(webhookEvent.FailureReason)
            ? "Payment failed at provider."
            : webhookEvent.FailureReason.Trim();

        var failResult = await executor.ExecuteAsync(async ct =>
        {
            var processedAt = timeProvider.GetUtcNow().UtcDateTime;
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(webhookEvent.OrderId), ct);
            if (order is null)
                return Result<bool>.Failure(OrdersErrors.OrderNotFound);

            processedEvents.Stage(webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, order.Id.Value, processedAt);

            if (order.Status != OrderStatus.PendingPayment)
                return Result<bool>.Success(false);

            reservationToRelease = order.ReservationId;
            order.MarkPaymentFailed(reason, processedAt);
            return Result<bool>.Success(true);
        }, cancellationToken);

        if (!failResult.IsSuccess)
        {
            return IsDuplicatePaymentEvent(failResult.Errors)
                ? DuplicateResult(webhookEvent)
                : Result<PaymentWebhookResultDto>.Failure(failResult.Errors);
        }

        if (failResult.Value && reservationToRelease.HasValue)
        {
            try
            {
                var releaseResult = await inventoryReservations.ReleaseReservationAsync(
                    reservationToRelease.Value,
                    $"Payment failed: {reason}",
                    SystemActor,
                    CancellationToken.None);

                if (!releaseResult.IsSuccess)
                {
                    logger.LogWarning("Payment failure released reservation {ReservationId} for order {OrderId} with errors: {ErrorCodes}",
                        reservationToRelease.Value, webhookEvent.OrderId, string.Join(",", releaseResult.Errors.Select(e => e.Code)));
                }
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Failed to release reservation {ReservationId} after payment failure for order {OrderId}.",
                    reservationToRelease.Value, webhookEvent.OrderId);
            }
        }

        return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
            webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId,
            Duplicate: !failResult.Value, Processed: failResult.Value));
    }

    private async Task<Result<PaymentWebhookResultDto>> HandlePaymentRefundedAsync(
        VerifiedPaymentWebhookEvent webhookEvent, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(webhookEvent.FailureReason)
            ? "Refund confirmed by payment provider."
            : webhookEvent.FailureReason.Trim();

        var refundResult = await executor.ExecuteAsync(async ct =>
        {
            var processedAt = timeProvider.GetUtcNow().UtcDateTime;
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(webhookEvent.OrderId), ct);
            if (order is null)
                return Result<bool>.Failure(OrdersErrors.OrderNotFound);

            processedEvents.Stage(webhookEvent.Provider, webhookEvent.ProviderEventId, webhookEvent.EventType, order.Id.Value, processedAt);

            if (order.Status is not (OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered) ||
                order.PaymentStatus != PaymentStatus.Captured)
            {
                return Result<bool>.Success(false);
            }

            order.MarkAsRefunded(reason, processedAt);
            return Result<bool>.Success(true);
        }, cancellationToken);

        if (!refundResult.IsSuccess)
        {
            return IsDuplicatePaymentEvent(refundResult.Errors)
                ? DuplicateResult(webhookEvent)
                : Result<PaymentWebhookResultDto>.Failure(refundResult.Errors);
        }

        return Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
            webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId,
            Duplicate: !refundResult.Value, Processed: refundResult.Value));
    }

    private static bool TryValidatePaidMoney(
        VerifiedPaymentWebhookEvent webhookEvent, OrderDetailsDto orderSnapshot, out Money paidMoney)
    {
        paidMoney = default;
        if (!webhookEvent.Amount.HasValue || string.IsNullOrWhiteSpace(webhookEvent.Currency))
            return false;

        try
        {
            var currency = Currency.From(webhookEvent.Currency);
            paidMoney = Money.From(webhookEvent.Amount.Value, currency);
        }
        catch (ArgumentException)
        {
            return false;
        }

        return string.Equals(paidMoney.Currency.Code, orderSnapshot.Currency, StringComparison.Ordinal) &&
               paidMoney.Amount == orderSnapshot.TotalAmount;
    }

    private static bool IsDuplicatePaymentEvent(IReadOnlyList<Error> errors) =>
        errors.Any(e => e.Code == OrdersErrors.DuplicatePaymentEvent.Code);

    private static Result<PaymentWebhookResultDto> DuplicateResult(VerifiedPaymentWebhookEvent webhookEvent) =>
        Result<PaymentWebhookResultDto>.Success(new PaymentWebhookResultDto(
            webhookEvent.ProviderEventId, webhookEvent.EventType, webhookEvent.OrderId,
            Duplicate: true, Processed: false, Note: "Event already processed."));

    private enum PaidTransitionOutcome
    {
        MarkedPaid,
        AlreadyPaid,
        ConcurrentlyClosed
    }

    private async Task<bool> EnsureInventoryFulfilledAsync(OrderDetailsDto order, CancellationToken cancellationToken)
    {
        if (order.ReservationId.HasValue)
        {
            var fulfill = await inventoryReservations.FulfillReservationAsync(
                order.ReservationId.Value, SystemActor, cancellationToken);

            if (fulfill.IsSuccess || fulfill.Errors.Any(e => e.Code == "inventory.reservation_already_fulfilled"))
                return true;

            logger.LogWarning(
                "Fulfilling original reservation {ReservationId} for order {OrderId} failed ({Errors}); attempting replacement reservation.",
                order.ReservationId.Value, order.Id, string.Join("; ", fulfill.Errors.Select(e => e.Code)));
        }

        // Fallback if original reservation expired just before webhook arrived: attempt fresh reserve + fulfill.
        var items = order.Items
            .Select(i => new ReserveOrderStockItemRequest(i.ProductId, i.ProductVariantId, i.Quantity))
            .ToArray();

        var reReserve = await inventoryReservations.ReserveForOrderAsync(
            new ReserveOrderStockRequest(order.Id, items, SystemActor, TimeSpan.FromMinutes(5)),
            cancellationToken);

        if (!reReserve.IsSuccess)
            return false;

        var reFulfill = await inventoryReservations.FulfillReservationAsync(
            reReserve.Value.Id, SystemActor, cancellationToken);

        return reFulfill.IsSuccess;
    }

    private async Task TriggerLatePaymentRefundAsync(
        OrderDetailsDto order, string paymentIntentId, string reason, CancellationToken cancellationToken)
    {
        try
        {
            var amount = Money.From(order.TotalAmount, Currency.From(order.Currency));
            var result = await paymentGateway.RefundAsync(
                new RefundPaymentRequest(order.Id, paymentIntentId, amount, reason, $"late-refund-{order.Id:N}-{paymentIntentId}"),
                cancellationToken);

            if (!result.IsSuccess)
            {
                logger.LogCritical(
                    "Automatic late-payment refund FAILED for order {OrderId} (PaymentIntent {PaymentIntentId}): {Errors}",
                    order.Id, paymentIntentId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
            else
            {
                logger.LogWarning(
                    "Automatic late-payment refund issued for order {OrderId} (PaymentIntent {PaymentIntentId}, Amount={Amount}, Currency={Currency}).",
                    order.Id, paymentIntentId, order.TotalAmount, order.Currency);
            }
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception,
                "Automatic late-payment refund threw an exception for order {OrderId} (PaymentIntent {PaymentIntentId}).",
                order.Id, paymentIntentId);
        }
    }
}
