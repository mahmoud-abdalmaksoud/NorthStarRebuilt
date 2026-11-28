using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

/// <summary>
/// Immutable append-only audit ledger entry capturing a single inventory quantity change.
/// </summary>
public sealed class StockMovement
{
    private StockMovement()
    {
        Reason = null!;
    }

    private StockMovement(
        StockMovementId id,
        InventoryItemId inventoryItemId,
        Guid productId,
        Guid? productVariantId,
        WarehouseId warehouseId,
        StockMovementType movementType,
        int quantity,
        int onHandDelta,
        int reservedDelta,
        int onHandAfter,
        int reservedAfter,
        Guid? referenceId,
        StockReferenceType referenceType,
        string reason,
        DateTime occurredAt,
        StockActor actorId)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        if (productVariantId == Guid.Empty)
            throw new ArgumentException("A product variant ID cannot be empty.", nameof(productVariantId));
        if (referenceId == Guid.Empty)
            throw new ArgumentException("A reference ID cannot be empty.", nameof(referenceId));
        if (!Enum.IsDefined(movementType))
            throw new ArgumentOutOfRangeException(nameof(movementType), "Unsupported stock movement type.");
        if (!Enum.IsDefined(referenceType))
            throw new ArgumentOutOfRangeException(nameof(referenceType), "Unsupported stock reference type.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegative(onHandAfter);
        ArgumentOutOfRangeException.ThrowIfNegative(reservedAfter);
        if (reservedAfter > onHandAfter)
            throw new ArgumentOutOfRangeException(nameof(reservedAfter), "Reserved quantity after movement cannot exceed on-hand quantity.");

        Id = StockMovementId.From(id.Value);
        InventoryItemId = InventoryItemId.From(inventoryItemId.Value);
        ProductId = productId;
        ProductVariantId = productVariantId;
        WarehouseId = WarehouseId.From(warehouseId.Value);
        MovementType = movementType;
        Quantity = quantity;
        OnHandDelta = onHandDelta;
        ReservedDelta = reservedDelta;
        OnHandAfter = onHandAfter;
        ReservedAfter = reservedAfter;
        ReferenceId = referenceId;
        ReferenceType = referenceType;
        Reason = InventoryAggregateRoot.ValidateReason(reason);
        OccurredAt = InventoryAggregateRoot.EnsureUtc(occurredAt);
        ActorId = StockActor.From(actorId.Value);
    }

    public StockMovementId Id { get; private set; }
    public InventoryItemId InventoryItemId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid? ProductVariantId { get; private set; }
    public WarehouseId WarehouseId { get; private set; }
    public StockMovementType MovementType { get; private set; }
    public int Quantity { get; private set; }
    public int OnHandDelta { get; private set; }
    public int ReservedDelta { get; private set; }
    public int OnHandAfter { get; private set; }
    public int ReservedAfter { get; private set; }
    public Guid? ReferenceId { get; private set; }
    public StockReferenceType ReferenceType { get; private set; }
    public string Reason { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public StockActor ActorId { get; private set; }

    internal static StockMovement Create(
        InventoryItemId inventoryItemId,
        Guid productId,
        Guid? productVariantId,
        WarehouseId warehouseId,
        StockMovementType movementType,
        int quantity,
        int onHandDelta,
        int reservedDelta,
        int onHandAfter,
        int reservedAfter,
        Guid? referenceId,
        StockReferenceType referenceType,
        string reason,
        DateTime occurredAt,
        StockActor actorId) =>
        new(StockMovementId.New(), inventoryItemId, productId, productVariantId, warehouseId,
            movementType, quantity, onHandDelta, reservedDelta, onHandAfter, reservedAfter,
            referenceId, referenceType, reason, occurredAt, actorId);
}
