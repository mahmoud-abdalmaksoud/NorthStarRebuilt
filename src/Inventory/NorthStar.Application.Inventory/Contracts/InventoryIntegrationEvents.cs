using MediatR;

namespace NorthStar.Application.Inventory.Contracts;

public sealed record StockReservedIntegrationEvent(
    Guid ReservationId,
    Guid OrderId,
    DateTime ExpiresAt,
    DateTime OccurredAt) : INotification;

public sealed record ReservationReleasedIntegrationEvent(
    Guid ReservationId,
    Guid OrderId,
    string Reason,
    DateTime OccurredAt) : INotification;

public sealed record ReservationFulfilledIntegrationEvent(
    Guid ReservationId,
    Guid OrderId,
    DateTime OccurredAt) : INotification;

public sealed record ReservationExpiredIntegrationEvent(
    Guid ReservationId,
    Guid OrderId,
    DateTime OccurredAt) : INotification;

public sealed record LowStockThresholdReachedIntegrationEvent(
    Guid InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int AvailableQuantity,
    int Threshold,
    DateTime OccurredAt) : INotification;

public sealed record StockDepletedIntegrationEvent(
    Guid InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    DateTime OccurredAt) : INotification;
