using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.Events;
using NorthStar.Domain.Inventory.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Inventory.Tests;

public sealed class InventoryItemTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc);
    private static readonly StockActor Admin = StockActor.From("admin-1");

    [Fact]
    public void Create_StartsAtZeroAndSupportsStandaloneAndVariantProducts()
    {
        var standalone = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), null, WarehouseId.New(), Now, lowStockThreshold: 5);
        Assert.Null(standalone.ProductVariantId);
        Assert.Equal(0, standalone.OnHandQuantity);
        Assert.Equal(0, standalone.ReservedQuantity);
        Assert.Equal(0, standalone.AvailableQuantity);
        Assert.True(standalone.IsOutOfStock());
        Assert.False(standalone.IsLowStock(10));

        var variant = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), Guid.NewGuid(), WarehouseId.New(), Now);
        Assert.NotNull(variant.ProductVariantId);
        Assert.Equal(10, variant.EffectiveLowStockThreshold(10));
    }

    [Fact]
    public void ReceiveReserveFulfillRelease_MaintainsInvariantAndAuditSnapshots()
    {
        var item = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), Guid.NewGuid(), WarehouseId.New(), Now, lowStockThreshold: 3);

        var receive = item.ReceiveStock(10, Admin, "Initial PO receipt", Now.AddMinutes(1));
        Assert.Equal(10, item.OnHandQuantity);
        Assert.Equal(0, item.ReservedQuantity);
        Assert.Equal(10, item.AvailableQuantity);
        Assert.Equal(StockMovementType.StockIn, receive.MovementType);
        Assert.Equal(10, receive.Quantity);
        Assert.Equal(10, receive.OnHandDelta);
        Assert.Equal(0, receive.ReservedDelta);
        Assert.Equal(10, receive.OnHandAfter);
        Assert.Equal(0, receive.ReservedAfter);

        var orderId = Guid.NewGuid();
        var reservationId = StockReservationId.New();
        var reserve = item.Reserve(4, reservationId, orderId, Admin, Now.AddMinutes(2), defaultLowStockThreshold: 3);
        Assert.Equal(10, item.OnHandQuantity);
        Assert.Equal(4, item.ReservedQuantity);
        Assert.Equal(6, item.AvailableQuantity);
        Assert.Equal(StockMovementType.Reservation, reserve.MovementType);
        Assert.Equal(0, reserve.OnHandDelta);
        Assert.Equal(4, reserve.ReservedDelta);
        Assert.Equal(10, reserve.OnHandAfter);
        Assert.Equal(4, reserve.ReservedAfter);

        // Fulfilling reduces both OnHand and Reserved while keeping Available unchanged.
        var fulfill = item.FulfillReservation(3, reservationId, orderId, Admin, Now.AddMinutes(3));
        Assert.Equal(7, item.OnHandQuantity);
        Assert.Equal(1, item.ReservedQuantity);
        Assert.Equal(6, item.AvailableQuantity);
        Assert.Equal(StockMovementType.ReservationFulfillment, fulfill.MovementType);
        Assert.Equal(-3, fulfill.OnHandDelta);
        Assert.Equal(-3, fulfill.ReservedDelta);
        Assert.Equal(7, fulfill.OnHandAfter);
        Assert.Equal(1, fulfill.ReservedAfter);

        // Releasing remaining 1 unit restores Available to 7.
        var release = item.ReleaseReservation(1, reservationId, orderId, Admin, "Partial cancellation", Now.AddMinutes(4));
        Assert.Equal(7, item.OnHandQuantity);
        Assert.Equal(0, item.ReservedQuantity);
        Assert.Equal(7, item.AvailableQuantity);
        Assert.Equal(StockMovementType.ReservationRelease, release.MovementType);
        Assert.Equal(0, release.OnHandDelta);
        Assert.Equal(-1, release.ReservedDelta);
    }

    [Fact]
    public void CannotReserveDecreaseOrAdjustBelowReservedQuantity()
    {
        var item = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), null, WarehouseId.New(), Now);
        item.ReceiveStock(5, Admin, "Seed", Now.AddMinutes(1));
        item.Reserve(4, StockReservationId.New(), Guid.NewGuid(), Admin, Now.AddMinutes(2));

        Assert.Equal(1, item.AvailableQuantity);
        Assert.Throws<InvalidOperationException>(() => item.Reserve(2, StockReservationId.New(), Guid.NewGuid(), Admin, Now.AddMinutes(3)));
        Assert.Throws<InvalidOperationException>(() => item.DecreaseStock(2, StockMovementType.DamagedStock, Admin, "Damaged", Now.AddMinutes(3)));
        Assert.Throws<InvalidOperationException>(() => item.AdjustStock(-2, Admin, "Cycle count", Now.AddMinutes(3)));

        // Adjusting by -1 brings Available to 0 while preserving all 4 reserved units.
        var adjustment = item.AdjustStock(-1, Admin, "Cycle count", Now.AddMinutes(4));
        Assert.Equal(4, item.OnHandQuantity);
        Assert.Equal(4, item.ReservedQuantity);
        Assert.Equal(0, item.AvailableQuantity);
        Assert.Equal(-1, adjustment.OnHandDelta);
        Assert.Equal(1, adjustment.Quantity);
    }

    [Fact]
    public void ThresholdEvents_AreEdgeTriggeredOnlyWhenCrossingBoundary()
    {
        var item = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), null, WarehouseId.New(), Now, lowStockThreshold: 3);
        item.ReceiveStock(5, Admin, "Seed", Now.AddMinutes(1));
        item.ClearDomainEvents();

        // 5 -> 4 (still above threshold 3): no low-stock event
        item.DecreaseStock(1, StockMovementType.StockOut, Admin, "Sample", Now.AddMinutes(2));
        Assert.DoesNotContain(item.DomainEvents, e => e is LowStockThresholdReachedDomainEvent or StockDepletedDomainEvent);

        item.ClearDomainEvents();
        // 4 -> 2 (crosses <= 3): emits LowStockThresholdReachedDomainEvent once
        item.DecreaseStock(2, StockMovementType.StockOut, Admin, "Sample", Now.AddMinutes(3));
        Assert.Single(item.DomainEvents.OfType<LowStockThresholdReachedDomainEvent>());
        Assert.Empty(item.DomainEvents.OfType<StockDepletedDomainEvent>());

        item.ClearDomainEvents();
        // 2 -> 1 (already below threshold): does NOT re-emit LowStockThresholdReachedDomainEvent
        item.DecreaseStock(1, StockMovementType.StockOut, Admin, "Sample", Now.AddMinutes(4));
        Assert.Empty(item.DomainEvents.OfType<LowStockThresholdReachedDomainEvent>());

        item.ClearDomainEvents();
        // 1 -> 0: emits StockDepletedDomainEvent
        item.DecreaseStock(1, StockMovementType.StockOut, Admin, "Last unit", Now.AddMinutes(5));
        Assert.Single(item.DomainEvents.OfType<StockDepletedDomainEvent>());
    }

    [Fact]
    public void StockTransfer_MovesStockAtomicallyAndGuardsCrossAggregateRules()
    {
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        var whA = WarehouseId.New();
        var whB = WarehouseId.New();

        var source = InventoryItem.Create(InventoryItemId.New(), productId, variantId, whA, Now);
        var dest = InventoryItem.Create(InventoryItemId.New(), productId, variantId, whB, Now);
        source.ReceiveStock(10, Admin, "Initial", Now.AddMinutes(1));

        var transferId = Guid.NewGuid();
        var result = StockTransfer.Execute(source, dest, 6, transferId, Admin, "Rebalance", Now.AddMinutes(2));

        Assert.Equal(4, source.OnHandQuantity);
        Assert.Equal(6, dest.OnHandQuantity);
        Assert.Equal(StockMovementType.TransferOut, result.OutboundMovement.MovementType);
        Assert.Equal(StockMovementType.TransferIn, result.InboundMovement.MovementType);
        Assert.Equal(transferId, result.OutboundMovement.ReferenceId);
        Assert.Equal(transferId, result.InboundMovement.ReferenceId);
        Assert.Single(dest.DomainEvents.OfType<StockTransferredDomainEvent>());

        // Reject same warehouse
        Assert.Throws<InvalidOperationException>(() =>
            StockTransfer.Execute(source, source, 1, Guid.NewGuid(), Admin, "Invalid", Now.AddMinutes(3)));

        // Reject mismatched product
        var otherProduct = InventoryItem.Create(InventoryItemId.New(), Guid.NewGuid(), variantId, whB, Now);
        Assert.Throws<InvalidOperationException>(() =>
            StockTransfer.Execute(source, otherProduct, 1, Guid.NewGuid(), Admin, "Mismatch", Now.AddMinutes(3)));
    }
}
