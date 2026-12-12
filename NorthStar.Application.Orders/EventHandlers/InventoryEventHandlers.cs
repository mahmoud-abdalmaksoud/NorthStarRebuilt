using MediatR;
using Microsoft.Extensions.Logging;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Commands;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders.EventHandlers;

/// <summary>
/// Reacts to Inventory integration events without coupling Inventory to Orders.
/// Automatically cancels unpaid orders whose stock reservation expired.
/// </summary>
public sealed class InventoryEventHandlers(
    IOrderRepository orderRepository,
    OrdersCommandExecutor executor,
    IPaymentGateway paymentGateway,
    TimeProvider timeProvider,
    ILogger<InventoryEventHandlers> logger)
    : INotificationHandler<ReservationExpiredIntegrationEvent>
{
    public async Task Handle(ReservationExpiredIntegrationEvent notification, CancellationToken cancellationToken)
    {
        try
        {
            string? paymentIntentToCancel = null;

            var outcome = await executor.ExecuteAsync(async ct =>
            {
                var order = await orderRepository.GetForUpdateAsync(OrderId.From(notification.OrderId), ct);
                if (order is null || order.Status != OrderStatus.PendingPayment)
                    return Result<bool>.Success(false);

                // Cash on Delivery orders do not expire on online payment reservation timeouts.
                if (order.PaymentMethod == PaymentMethod.CashOnDelivery)
                    return Result<bool>.Success(false);

                // Ignore stale expiration notifications if a newer reservation replaced the expired one.
                if (order.ReservationId.HasValue && order.ReservationId.Value != notification.ReservationId)
                    return Result<bool>.Success(false);

                paymentIntentToCancel = order.PaymentIntentId;
                order.Cancel("Stock reservation expired before payment was completed.", timeProvider.GetUtcNow().UtcDateTime);
                return Result<bool>.Success(true);
            }, cancellationToken);

            if (outcome.IsSuccess && outcome.Value)
            {
                logger.LogInformation(
                    "Order auto-cancelled after stock reservation expired. OrderId={OrderId}, ReservationId={ReservationId}",
                    notification.OrderId, notification.ReservationId);

                if (!string.IsNullOrWhiteSpace(paymentIntentToCancel))
                {
                    try
                    {
                        await paymentGateway.CancelPaymentIntentAsync(paymentIntentToCancel, CancellationToken.None);
                    }
                    catch (Exception exception)
                    {
                        logger.LogWarning(exception,
                            "Order {OrderId} cancelled after reservation expiration, but cancelling payment intent {PaymentIntentId} failed.",
                            notification.OrderId, paymentIntentToCancel);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception,
                "Orders failed to handle ReservationExpiredIntegrationEvent for order {OrderId} (reservation {ReservationId}).",
                notification.OrderId, notification.ReservationId);
        }
    }
}
