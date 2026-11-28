using System.Text.Json;
using MediatR;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.Events;

namespace NorthStar.Persistence.Inventory.Outbox;

public static class InventoryOutboxMapper
{
    public static InventoryOutboxMessage? ToOutboxMessage(IInventoryDomainEvent domainEvent)
    {
        (string EventType, object Payload)? mapped = domainEvent switch
        {
            StockReservedDomainEvent e => (nameof(StockReservedIntegrationEvent),
                new StockReservedIntegrationEvent(e.ReservationId.Value, e.OrderId, e.ExpiresAt, e.OccurredAt)),
            ReservationReleasedDomainEvent e => (nameof(ReservationReleasedIntegrationEvent),
                new ReservationReleasedIntegrationEvent(e.ReservationId.Value, e.OrderId, e.Reason, e.OccurredAt)),
            ReservationFulfilledDomainEvent e => (nameof(ReservationFulfilledIntegrationEvent),
                new ReservationFulfilledIntegrationEvent(e.ReservationId.Value, e.OrderId, e.OccurredAt)),
            ReservationExpiredDomainEvent e => (nameof(ReservationExpiredIntegrationEvent),
                new ReservationExpiredIntegrationEvent(e.ReservationId.Value, e.OrderId, e.OccurredAt)),
            LowStockThresholdReachedDomainEvent e => (nameof(LowStockThresholdReachedIntegrationEvent),
                new LowStockThresholdReachedIntegrationEvent(e.InventoryItemId.Value, e.ProductId, e.ProductVariantId,
                    e.WarehouseId.Value, e.AvailableQuantity, e.Threshold, e.OccurredAt)),
            StockDepletedDomainEvent e => (nameof(StockDepletedIntegrationEvent),
                new StockDepletedIntegrationEvent(e.InventoryItemId.Value, e.ProductId, e.ProductVariantId,
                    e.WarehouseId.Value, e.OccurredAt)),
            _ => null
        };

        if (mapped is null) return null;

        var json = JsonSerializer.Serialize(mapped.Value.Payload, mapped.Value.Payload.GetType());
        return new InventoryOutboxMessage(Guid.NewGuid(), mapped.Value.EventType, json, domainEvent.OccurredAt);
    }

    public static INotification? Deserialize(InventoryOutboxMessage message) => message.EventType switch
    {
        nameof(StockReservedIntegrationEvent) => JsonSerializer.Deserialize<StockReservedIntegrationEvent>(message.Payload),
        nameof(ReservationReleasedIntegrationEvent) => JsonSerializer.Deserialize<ReservationReleasedIntegrationEvent>(message.Payload),
        nameof(ReservationFulfilledIntegrationEvent) => JsonSerializer.Deserialize<ReservationFulfilledIntegrationEvent>(message.Payload),
        nameof(ReservationExpiredIntegrationEvent) => JsonSerializer.Deserialize<ReservationExpiredIntegrationEvent>(message.Payload),
        nameof(LowStockThresholdReachedIntegrationEvent) => JsonSerializer.Deserialize<LowStockThresholdReachedIntegrationEvent>(message.Payload),
        nameof(StockDepletedIntegrationEvent) => JsonSerializer.Deserialize<StockDepletedIntegrationEvent>(message.Payload),
        _ => null
    };
}
