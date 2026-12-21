using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.EventHandlers;

/// <summary>
/// Reacts to authoritative integration events published by the Payments module outbox
/// so Orders and Inventory remain consistent without Orders depending on Stripe SDK types.
/// </summary>
public sealed class PaymentEventHandlers(
    IOrderReadRepository orderReadRepository,
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    IInventoryReservationService inventoryReservations,
    TimeProvider timeProvider,
    ILogger<PaymentEventHandlers> logger,
    IPaymentsService? paymentsService = null)
    : INotificationHandler<PaymentSucceededIntegrationEvent>,
      INotificationHandler<PaymentFailedIntegrationEvent>,
      INotificationHandler<PaymentExpiredIntegrationEvent>,
      INotificationHandler<PaymentRefundedIntegrationEvent>
{
    private const string SystemActor = "system:payments-module";

    public async Task Handle(PaymentSucceededIntegrationEvent notification, CancellationToken cancellationToken)
    {
        var orderSnapshot = await orderReadRepository.GetByIdAsync(notification.OrderId, cancellationToken);
        if (orderSnapshot is null)
        {
            logger.LogWarning("Received PaymentSucceededIntegrationEvent for unknown order {OrderId} (PaymentId={PaymentId}).",
                notification.OrderId, notification.PaymentId);
            return;
        }

        if (orderSnapshot.Status == OrderStatus.Refunded)
            return;

        // Cash on Delivery payments are settled directly via staff confirmation after delivery; never auto-refund via Stripe.
        if (orderSnapshot.PaymentMethod == PaymentMethod.CashOnDelivery ||
            string.Equals(notification.Provider, "cash_on_delivery", StringComparison.OrdinalIgnoreCase))
        {
            if (orderSnapshot.Status == OrderStatus.Delivered && orderSnapshot.PaymentStatus == PaymentStatus.Pending)
            {
                Money codPaidMoney;
                try
                {
                    codPaidMoney = Money.From(notification.Amount, Currency.From(notification.Currency));
                }
                catch (ArgumentException)
                {
                    return;
                }

                await executor.ExecuteAsync(async ct =>
                {
                    var order = await orderRepository.GetForUpdateAsync(OrderId.From(orderSnapshot.Id), ct);
                    if (order is null ||
                        order.PaymentMethod != PaymentMethod.CashOnDelivery ||
                        order.Status != OrderStatus.Delivered ||
                        order.PaymentStatus != PaymentStatus.Pending)
                    {
                        return Result<bool>.Success(false);
                    }

                    var paymentRef = !string.IsNullOrWhiteSpace(order.PaymentIntentId)
                        ? order.PaymentIntentId
                        : notification.PaymentReference;
                    order.ConfirmCashOnDeliveryPayment(paymentRef, codPaidMoney, timeProvider.GetUtcNow().UtcDateTime);
                    return Result<bool>.Success(true);
                }, cancellationToken);
            }

            return;
        }

        if (orderSnapshot.Status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered)
        {
            // Defense-in-depth: if a second distinct payment session settled on an already-paid order, refund the duplicate charge.
            if (!string.IsNullOrWhiteSpace(orderSnapshot.PaymentIntentId) &&
                !string.IsNullOrWhiteSpace(notification.PaymentReference) &&
                !string.Equals(orderSnapshot.PaymentIntentId, notification.PaymentReference, StringComparison.Ordinal))
            {
                logger.LogCritical(
                    "Duplicate payment {PaymentId} ({PaymentReference}) succeeded for already-paid order {OrderId} (primary reference {PrimaryReference}). Initiating automatic refund.",
                    notification.PaymentId, notification.PaymentReference, orderSnapshot.Id, orderSnapshot.PaymentIntentId);
                await TriggerLatePaymentRefundAsync(
                    orderSnapshot,
                    notification.PaymentReference,
                    $"Duplicate payment {notification.PaymentId} settled for already-paid order.",
                    cancellationToken,
                    $"duplicate-refund-{notification.PaymentId:N}");
            }

            return;
        }

        Money paidMoney;
        try
        {
            paidMoney = Money.From(notification.Amount, Currency.From(notification.Currency));
        }
        catch (ArgumentException)
        {
            logger.LogError("Invalid currency or amount in PaymentSucceededIntegrationEvent for order {OrderId}.", notification.OrderId);
            return;
        }

        if (!string.Equals(paidMoney.Currency.Code, orderSnapshot.Currency, StringComparison.Ordinal) ||
            paidMoney.Amount != orderSnapshot.TotalAmount)
        {
            logger.LogError(
                "PaymentSucceededIntegrationEvent amount/currency mismatch for order {OrderId}: expected {ExpectedAmount} {ExpectedCurrency}, got {ActualAmount} {ActualCurrency}.",
                orderSnapshot.Id, orderSnapshot.TotalAmount, orderSnapshot.Currency, paidMoney.Amount, paidMoney.Currency.Code);
            return;
        }

        // Late payment arriving after order cancellation or failure -> automatic refund so stock is never oversold.
        if (orderSnapshot.Status != OrderStatus.PendingPayment)
        {
            await TriggerLatePaymentRefundAsync(
                orderSnapshot,
                notification.PaymentReference,
                $"Payment succeeded after order entered status '{orderSnapshot.Status}'.",
                cancellationToken);
            return;
        }

        var inventoryFulfilled = await EnsureInventoryFulfilledAsync(orderSnapshot, cancellationToken);
        if (!inventoryFulfilled)
        {
            await TriggerLatePaymentRefundAsync(
                orderSnapshot,
                notification.PaymentReference,
                "Inventory reservation expired and replacement stock was unavailable.",
                cancellationToken);

            await executor.ExecuteAsync(async ct =>
            {
                var order = await orderRepository.GetForUpdateAsync(OrderId.From(orderSnapshot.Id), ct);
                if (order is not null && order.Status == OrderStatus.PendingPayment)
                {
                    order.Cancel(
                        "Payment arrived after reservation expiration and stock was unavailable; automatic refund initiated.",
                        timeProvider.GetUtcNow().UtcDateTime);
                }

                return Result<bool>.Success(true);
            }, cancellationToken);

            return;
        }

        var paidResult = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(orderSnapshot.Id), ct);
            if (order is null)
                return Result<PaidOutcome>.Failure(OrdersErrors.OrderNotFound);

            if (order.Status is OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered or OrderStatus.Refunded)
                return Result<PaidOutcome>.Success(PaidOutcome.AlreadyPaid);

            if (order.Status != OrderStatus.PendingPayment)
                return Result<PaidOutcome>.Success(PaidOutcome.ConcurrentlyClosed);

            var paymentRef = !string.IsNullOrWhiteSpace(order.PaymentIntentId)
                ? order.PaymentIntentId
                : notification.PaymentReference;

            order.MarkAsPaid(paymentRef, paidMoney, timeProvider.GetUtcNow().UtcDateTime);
            return Result<PaidOutcome>.Success(PaidOutcome.MarkedPaid);
        }, cancellationToken);

        if (paidResult.IsSuccess && paidResult.Value == PaidOutcome.ConcurrentlyClosed)
        {
            logger.LogCritical(
                "Order {OrderId} closed concurrently during PaymentSucceededIntegrationEvent handling. Initiating automatic refund.",
                orderSnapshot.Id);
            await TriggerLatePaymentRefundAsync(
                orderSnapshot,
                notification.PaymentReference,
                "Order closed concurrently during payment confirmation.",
                cancellationToken);
        }
        else if (paidResult.IsSuccess && paidResult.Value == PaidOutcome.MarkedPaid)
        {
            logger.LogInformation(
                "Order marked Paid from Payments integration event. OrderId={OrderId}, PaymentId={PaymentId}, Provider={Provider}",
                orderSnapshot.Id, notification.PaymentId, notification.Provider);
        }
    }

    public async Task Handle(PaymentFailedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        Guid? reservationToRelease = null;
        var reason = string.IsNullOrWhiteSpace(notification.Reason)
            ? "Payment failed at payment provider."
            : notification.Reason.Trim();

        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(notification.OrderId), ct);
            if (order is null || order.Status != OrderStatus.PendingPayment)
                return Result<bool>.Success(false);

            reservationToRelease = order.ReservationId;
            order.MarkPaymentFailed(reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<bool>.Success(true);
        }, cancellationToken);

        if (result.IsSuccess && result.Value && reservationToRelease.HasValue)
        {
            await ReleaseReservationBestEffortAsync(reservationToRelease.Value, $"Payment failed: {reason}", notification.OrderId);
        }
    }

    public async Task Handle(PaymentExpiredIntegrationEvent notification, CancellationToken cancellationToken)
    {
        Guid? reservationToRelease = null;
        const string reason = "Payment checkout session expired before payment was completed.";

        var result = await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(notification.OrderId), ct);
            if (order is null || order.Status != OrderStatus.PendingPayment)
                return Result<bool>.Success(false);

            reservationToRelease = order.ReservationId;
            order.Cancel(reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<bool>.Success(true);
        }, cancellationToken);

        if (result.IsSuccess && result.Value && reservationToRelease.HasValue)
        {
            await ReleaseReservationBestEffortAsync(reservationToRelease.Value, reason, notification.OrderId);
        }
    }

    public async Task Handle(PaymentRefundedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        var reason = string.IsNullOrWhiteSpace(notification.Reason)
            ? "Refund confirmed by payment provider."
            : notification.Reason.Trim();

        await executor.ExecuteAsync(async ct =>
        {
            var order = await orderRepository.GetForUpdateAsync(OrderId.From(notification.OrderId), ct);
            if (order is null)
                return Result<bool>.Success(false);

            if (order.Status == OrderStatus.Refunded)
                return Result<bool>.Success(false);

            if (order.Status is not (OrderStatus.Paid or OrderStatus.Processing or OrderStatus.Shipped or OrderStatus.Delivered) ||
                order.PaymentStatus != PaymentStatus.Captured)
            {
                return Result<bool>.Success(false);
            }

            order.MarkAsRefunded(reason, timeProvider.GetUtcNow().UtcDateTime);
            return Result<bool>.Success(true);
        }, cancellationToken);
    }

    private async Task<bool> EnsureInventoryFulfilledAsync(OrderDetailsDto order, CancellationToken cancellationToken)
    {
        if (order.ReservationId.HasValue)
        {
            var fulfill = await inventoryReservations.FulfillReservationAsync(
                order.ReservationId.Value, SystemActor, cancellationToken);

            if (fulfill.IsSuccess || fulfill.Errors.Any(e => e.Code == "inventory.reservation_already_fulfilled"))
                return true;
        }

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

    private async Task ReleaseReservationBestEffortAsync(Guid reservationId, string reason, Guid orderId)
    {
        try
        {
            var result = await inventoryReservations.ReleaseReservationAsync(
                reservationId, reason, SystemActor, CancellationToken.None);
            if (!result.IsSuccess)
            {
                logger.LogWarning("Releasing reservation {ReservationId} for order {OrderId} returned errors: {Errors}",
                    reservationId, orderId, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Failed to release reservation {ReservationId} for order {OrderId}.", reservationId, orderId);
        }
    }

    private async Task TriggerLatePaymentRefundAsync(
        OrderDetailsDto order, string paymentReference, string reason, CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        if (paymentsService is null)
        {
            logger.LogCritical("Cannot trigger automatic late-payment refund for order {OrderId}: IPaymentsService is unavailable.", order.Id);
            return;
        }

        try
        {
            var result = await paymentsService.RefundOrderPaymentAsync(
                new RefundOrderPaymentRequest(
                    order.Id,
                    paymentReference,
                    order.TotalAmount,
                    order.Currency,
                    reason,
                    idempotencyKey ?? $"late-refund-{order.Id:N}"),
                cancellationToken);

            if (!result.IsSuccess)
            {
                logger.LogCritical("Automatic late-payment refund FAILED for order {OrderId}: {Errors}",
                    order.Id, string.Join("; ", result.Errors.Select(e => e.Code)));
            }
        }
        catch (Exception exception)
        {
            logger.LogCritical(exception, "Automatic late-payment refund threw an exception for order {OrderId}.", order.Id);
        }
    }

    private enum PaidOutcome
    {
        MarkedPaid,
        AlreadyPaid,
        ConcurrentlyClosed
    }
}
