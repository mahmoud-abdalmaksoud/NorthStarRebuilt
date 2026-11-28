using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.Events;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

/// <summary>
/// Aggregate root representing stock balances for one (Product, optional Variant, Warehouse) combination.
/// Enforces the invariant: AvailableQuantity = OnHandQuantity - ReservedQuantity >= 0.
/// </summary>
public sealed class InventoryItem : InventoryAggregateRoot
{
    private InventoryItem()
    {
    }

    private InventoryItem(InventoryItemId id, Guid productId, Guid? productVariantId,
        WarehouseId warehouseId, DateTime utcNow, int? lowStockThreshold)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        if (productVariantId == Guid.Empty)
            throw new ArgumentException("A product variant ID cannot be empty.", nameof(productVariantId));
        if (lowStockThreshold is < 0)
            throw new ArgumentOutOfRangeException(nameof(lowStockThreshold), "Low-stock threshold cannot be negative.");

        Id = InventoryItemId.From(id.Value);
        ProductId = productId;
        ProductVariantId = productVariantId;
        WarehouseId = WarehouseId.From(warehouseId.Value);
        OnHandQuantity = 0;
        ReservedQuantity = 0;
        LowStockThreshold = lowStockThreshold;
        CreatedAt = EnsureUtc(utcNow);
    }

    public InventoryItemId Id { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid? ProductVariantId { get; private set; }
    public WarehouseId WarehouseId { get; private set; }
    public int OnHandQuantity { get; private set; }
    public int ReservedQuantity { get; private set; }
    public int AvailableQuantity => OnHandQuantity - ReservedQuantity;
    public int? LowStockThreshold { get; private set; }

    public static InventoryItem Create(InventoryItemId id, Guid productId, Guid? productVariantId,
        WarehouseId warehouseId, DateTime utcNow, int? lowStockThreshold = null) =>
        new(id, productId, productVariantId, warehouseId, utcNow, lowStockThreshold);

    public int EffectiveLowStockThreshold(int defaultThreshold)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(defaultThreshold);
        return LowStockThreshold ?? defaultThreshold;
    }

    public bool IsOutOfStock() => AvailableQuantity == 0;

    public bool IsLowStock(int defaultThreshold) =>
        AvailableQuantity > 0 && AvailableQuantity <= EffectiveLowStockThreshold(defaultThreshold);

    public void SetLowStockThreshold(int? threshold, DateTime utcNow)
    {
        if (threshold is < 0)
            throw new ArgumentOutOfRangeException(nameof(threshold), "Low-stock threshold cannot be negative.");

        LowStockThreshold = threshold;
        Touch(utcNow);
    }

    public StockMovement ReceiveStock(int quantity, StockActor actor, string reason, DateTime utcNow,
        Guid? referenceId = null, StockReferenceType referenceType = StockReferenceType.PurchaseReceipt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var normalizedNow = EnsureUtc(utcNow);
        OnHandQuantity = checked(OnHandQuantity + quantity);
        Touch(normalizedNow);

        RaiseDomainEvent(new StockReceivedDomainEvent(
            Id, ProductId, ProductVariantId, WarehouseId, quantity, OnHandQuantity, normalizedNow));

        return CreateMovement(StockMovementType.StockIn, quantity, quantity, 0,
            referenceId, referenceType, reason, normalizedNow, actor);
    }

    public StockMovement IncreaseStock(int quantity, StockMovementType movementType, StockActor actor,
        string reason, DateTime utcNow, Guid? referenceId = null,
        StockReferenceType referenceType = StockReferenceType.None)
    {
        if (movementType is not (StockMovementType.StockIn or StockMovementType.Return))
            throw new ArgumentException("IncreaseStock only supports StockIn or Return movement types.", nameof(movementType));

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var normalizedNow = EnsureUtc(utcNow);
        OnHandQuantity = checked(OnHandQuantity + quantity);
        Touch(normalizedNow);

        RaiseDomainEvent(new StockReceivedDomainEvent(
            Id, ProductId, ProductVariantId, WarehouseId, quantity, OnHandQuantity, normalizedNow));

        return CreateMovement(movementType, quantity, quantity, 0,
            referenceId, referenceType, reason, normalizedNow, actor);
    }

    public StockMovement DecreaseStock(int quantity, StockMovementType movementType, StockActor actor,
        string reason, DateTime utcNow, Guid? referenceId = null,
        StockReferenceType referenceType = StockReferenceType.None, int defaultLowStockThreshold = 0)
    {
        if (movementType is not (StockMovementType.StockOut or StockMovementType.DamagedStock))
            throw new ArgumentException("DecreaseStock only supports StockOut or DamagedStock movement types.", nameof(movementType));

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > AvailableQuantity)
            throw new InvalidOperationException("Insufficient available stock to complete the deduction.");

        var normalizedNow = EnsureUtc(utcNow);
        var previousAvailable = AvailableQuantity;
        OnHandQuantity -= quantity;
        Touch(normalizedNow);

        RaiseDomainEvent(new StockAdjustedDomainEvent(
            Id, ProductId, ProductVariantId, WarehouseId, -quantity, OnHandQuantity, normalizedNow));
        RaiseAvailabilityTransitionEvents(previousAvailable, defaultLowStockThreshold, normalizedNow);

        return CreateMovement(movementType, quantity, -quantity, 0,
            referenceId, referenceType, reason, normalizedNow, actor);
    }

    public StockMovement AdjustStock(int quantityDelta, StockActor actor, string reason, DateTime utcNow,
        Guid? referenceId = null, StockReferenceType referenceType = StockReferenceType.ManualAdjustment,
        int defaultLowStockThreshold = 0)
    {
        if (quantityDelta == 0)
            throw new ArgumentOutOfRangeException(nameof(quantityDelta), "Stock adjustment delta cannot be zero.");

        var normalizedNow = EnsureUtc(utcNow);
        var previousAvailable = AvailableQuantity;
        var nextOnHand = checked(OnHandQuantity + quantityDelta);
        if (nextOnHand < ReservedQuantity)
            throw new InvalidOperationException("Stock adjustment cannot reduce on-hand quantity below reserved quantity.");

        OnHandQuantity = nextOnHand;
        Touch(normalizedNow);

        RaiseDomainEvent(new StockAdjustedDomainEvent(
            Id, ProductId, ProductVariantId, WarehouseId, quantityDelta, OnHandQuantity, normalizedNow));
        if (quantityDelta < 0)
            RaiseAvailabilityTransitionEvents(previousAvailable, defaultLowStockThreshold, normalizedNow);

        return CreateMovement(StockMovementType.Adjustment, Math.Abs(quantityDelta), quantityDelta, 0,
            referenceId, referenceType, reason, normalizedNow, actor);
    }

    public StockMovement Reserve(int quantity, StockReservationId reservationId, Guid orderId,
        StockActor actor, DateTime utcNow, int defaultLowStockThreshold = 0)
    {
        StockReservationId.From(reservationId.Value);
        if (orderId == Guid.Empty)
            throw new ArgumentException("An order ID cannot be empty.", nameof(orderId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > AvailableQuantity)
            throw new InvalidOperationException("Insufficient available stock for reservation.");

        var normalizedNow = EnsureUtc(utcNow);
        var previousAvailable = AvailableQuantity;
        ReservedQuantity = checked(ReservedQuantity + quantity);
        Touch(normalizedNow);

        RaiseAvailabilityTransitionEvents(previousAvailable, defaultLowStockThreshold, normalizedNow);

        return CreateMovement(StockMovementType.Reservation, quantity, 0, quantity,
            orderId, StockReferenceType.Order, $"Reserved for order {orderId} (reservation {reservationId}).",
            normalizedNow, actor);
    }

    public StockMovement ReleaseReservation(int quantity, StockReservationId reservationId, Guid orderId,
        StockActor actor, string reason, DateTime utcNow,
        StockReferenceType referenceType = StockReferenceType.Reservation)
    {
        StockReservationId.From(reservationId.Value);
        if (orderId == Guid.Empty)
            throw new ArgumentException("An order ID cannot be empty.", nameof(orderId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > ReservedQuantity)
            throw new InvalidOperationException("Cannot release more stock than is currently reserved.");

        var normalizedNow = EnsureUtc(utcNow);
        ReservedQuantity -= quantity;
        Touch(normalizedNow);

        return CreateMovement(StockMovementType.ReservationRelease, quantity, 0, -quantity,
            orderId, referenceType, reason, normalizedNow, actor);
    }

    public StockMovement FulfillReservation(int quantity, StockReservationId reservationId, Guid orderId,
        StockActor actor, DateTime utcNow)
    {
        StockReservationId.From(reservationId.Value);
        if (orderId == Guid.Empty)
            throw new ArgumentException("An order ID cannot be empty.", nameof(orderId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > ReservedQuantity || quantity > OnHandQuantity)
            throw new InvalidOperationException("Cannot fulfill more stock than is currently reserved and on hand.");

        var normalizedNow = EnsureUtc(utcNow);
        OnHandQuantity -= quantity;
        ReservedQuantity -= quantity;
        Touch(normalizedNow);

        return CreateMovement(StockMovementType.ReservationFulfillment, quantity, -quantity, -quantity,
            orderId, StockReferenceType.Order, $"Fulfilled for order {orderId} (reservation {reservationId}).",
            normalizedNow, actor);
    }

    internal StockMovement TransferOut(int quantity, Guid transferId, StockActor actor, string reason,
        DateTime utcNow, int defaultLowStockThreshold = 0)
    {
        if (transferId == Guid.Empty)
            throw new ArgumentException("A transfer ID cannot be empty.", nameof(transferId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > AvailableQuantity)
            throw new InvalidOperationException("Insufficient available stock to transfer out.");

        var normalizedNow = EnsureUtc(utcNow);
        var previousAvailable = AvailableQuantity;
        OnHandQuantity -= quantity;
        Touch(normalizedNow);

        RaiseAvailabilityTransitionEvents(previousAvailable, defaultLowStockThreshold, normalizedNow);

        return CreateMovement(StockMovementType.TransferOut, quantity, -quantity, 0,
            transferId, StockReferenceType.StockTransfer, reason, normalizedNow, actor);
    }

    internal StockMovement TransferIn(int quantity, Guid transferId, StockActor actor, string reason,
        DateTime utcNow)
    {
        if (transferId == Guid.Empty)
            throw new ArgumentException("A transfer ID cannot be empty.", nameof(transferId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        var normalizedNow = EnsureUtc(utcNow);
        OnHandQuantity = checked(OnHandQuantity + quantity);
        Touch(normalizedNow);

        return CreateMovement(StockMovementType.TransferIn, quantity, quantity, 0,
            transferId, StockReferenceType.StockTransfer, reason, normalizedNow, actor);
    }

    internal void RecordTransferredEvent(StockTransferredDomainEvent domainEvent) => RaiseDomainEvent(domainEvent);

    private void RaiseAvailabilityTransitionEvents(int previousAvailable, int defaultLowStockThreshold, DateTime occurredAt)
    {
        var threshold = EffectiveLowStockThreshold(defaultLowStockThreshold);
        if (previousAvailable > threshold && AvailableQuantity <= threshold)
        {
            RaiseDomainEvent(new LowStockThresholdReachedDomainEvent(
                Id, ProductId, ProductVariantId, WarehouseId, AvailableQuantity, threshold, occurredAt));
        }

        if (previousAvailable > 0 && AvailableQuantity == 0)
        {
            RaiseDomainEvent(new StockDepletedDomainEvent(
                Id, ProductId, ProductVariantId, WarehouseId, occurredAt));
        }
    }

    private StockMovement CreateMovement(StockMovementType movementType, int quantity, int onHandDelta,
        int reservedDelta, Guid? referenceId, StockReferenceType referenceType, string reason,
        DateTime occurredAt, StockActor actor) =>
        StockMovement.Create(Id, ProductId, ProductVariantId, WarehouseId, movementType,
            quantity, onHandDelta, reservedDelta, OnHandQuantity, ReservedQuantity,
            referenceId, referenceType, reason, occurredAt, actor);
}
