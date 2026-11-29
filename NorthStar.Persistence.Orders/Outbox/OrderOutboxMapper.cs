using System.Text.Json;
using MediatR;
using NorthStar.Application.Orders.Contracts;
using NorthStar.Domain.Orders.Common;
using NorthStar.Domain.Orders.Events;

namespace NorthStar.Persistence.Orders.Outbox;

public static class OrderOutboxMapper
{
    public static OrderOutboxMessage? ToOutboxMessage(IOrderDomainEvent domainEvent)
    {
        (string EventType, object Payload)? mapped = domainEvent switch
        {
            OrderCreatedDomainEvent e => (nameof(OrderCreatedIntegrationEvent),
                new OrderCreatedIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.CustomerId.Value,
                    e.TotalAmount.Amount, e.TotalAmount.Currency.Code, e.OccurredAt)),
            OrderPaidDomainEvent e => (nameof(OrderPaidIntegrationEvent),
                new OrderPaidIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.CustomerId.Value,
                    e.PaymentIntentId, e.TotalAmount.Amount, e.TotalAmount.Currency.Code, e.OccurredAt)),
            OrderPaymentFailedDomainEvent e => (nameof(OrderPaymentFailedIntegrationEvent),
                new OrderPaymentFailedIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.CustomerId.Value,
                    e.Reason, e.OccurredAt)),
            OrderProcessingStartedDomainEvent e => (nameof(OrderProcessingStartedIntegrationEvent),
                new OrderProcessingStartedIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.OccurredAt)),
            OrderShippedDomainEvent e => (nameof(OrderShippedIntegrationEvent),
                new OrderShippedIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.Carrier, e.TrackingNumber, e.OccurredAt)),
            OrderDeliveredDomainEvent e => (nameof(OrderDeliveredIntegrationEvent),
                new OrderDeliveredIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.OccurredAt)),
            OrderCancelledDomainEvent e => (nameof(OrderCancelledIntegrationEvent),
                new OrderCancelledIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.CustomerId.Value,
                    e.ReservationId, e.Reason, e.OccurredAt)),
            OrderRefundedDomainEvent e => (nameof(OrderRefundedIntegrationEvent),
                new OrderRefundedIntegrationEvent(e.OrderId.Value, e.OrderNumber.Value, e.CustomerId.Value,
                    e.RefundedAmount.Amount, e.RefundedAmount.Currency.Code, e.Reason, e.OccurredAt)),
            _ => null
        };

        if (mapped is null) return null;

        var json = JsonSerializer.Serialize(mapped.Value.Payload, mapped.Value.Payload.GetType());
        return new OrderOutboxMessage(Guid.NewGuid(), mapped.Value.EventType, json, domainEvent.OccurredAt);
    }

    public static INotification? Deserialize(OrderOutboxMessage message) => message.EventType switch
    {
        nameof(OrderCreatedIntegrationEvent) => JsonSerializer.Deserialize<OrderCreatedIntegrationEvent>(message.Payload),
        nameof(OrderPaidIntegrationEvent) => JsonSerializer.Deserialize<OrderPaidIntegrationEvent>(message.Payload),
        nameof(OrderPaymentFailedIntegrationEvent) => JsonSerializer.Deserialize<OrderPaymentFailedIntegrationEvent>(message.Payload),
        nameof(OrderProcessingStartedIntegrationEvent) => JsonSerializer.Deserialize<OrderProcessingStartedIntegrationEvent>(message.Payload),
        nameof(OrderShippedIntegrationEvent) => JsonSerializer.Deserialize<OrderShippedIntegrationEvent>(message.Payload),
        nameof(OrderDeliveredIntegrationEvent) => JsonSerializer.Deserialize<OrderDeliveredIntegrationEvent>(message.Payload),
        nameof(OrderCancelledIntegrationEvent) => JsonSerializer.Deserialize<OrderCancelledIntegrationEvent>(message.Payload),
        nameof(OrderRefundedIntegrationEvent) => JsonSerializer.Deserialize<OrderRefundedIntegrationEvent>(message.Payload),
        _ => null
    };
}
