using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory.Events;

public sealed record StockReceivedDomainEvent(
    InventoryItemId InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId WarehouseId,
    int Quantity,
    int NewOnHandQuantity,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record StockAdjustedDomainEvent(
    InventoryItemId InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId WarehouseId,
    int QuantityDelta,
    int NewOnHandQuantity,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record StockTransferredDomainEvent(
    Guid TransferId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId SourceWarehouseId,
    WarehouseId DestinationWarehouseId,
    int Quantity,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record StockReservedDomainEvent(
    StockReservationId ReservationId,
    Guid OrderId,
    DateTime ExpiresAt,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record ReservationReleasedDomainEvent(
    StockReservationId ReservationId,
    Guid OrderId,
    string Reason,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record ReservationFulfilledDomainEvent(
    StockReservationId ReservationId,
    Guid OrderId,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record ReservationExpiredDomainEvent(
    StockReservationId ReservationId,
    Guid OrderId,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record LowStockThresholdReachedDomainEvent(
    InventoryItemId InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId WarehouseId,
    int AvailableQuantity,
    int Threshold,
    DateTime OccurredAt) : IInventoryDomainEvent;

public sealed record StockDepletedDomainEvent(
    InventoryItemId InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    WarehouseId WarehouseId,
    DateTime OccurredAt) : IInventoryDomainEvent;
