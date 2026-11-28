using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.Events;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

public sealed record StockTransferResult(Guid TransferId, StockMovement OutboundMovement, StockMovement InboundMovement);

/// <summary>
/// Domain service coordinating an atomic stock transfer between two warehouses for the same product/variant.
/// </summary>
public static class StockTransfer
{
    public static StockTransferResult Execute(
        InventoryItem source,
        InventoryItem destination,
        int quantity,
        Guid transferId,
        StockActor actor,
        string reason,
        DateTime utcNow,
        int defaultLowStockThreshold = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        if (transferId == Guid.Empty)
            throw new ArgumentException("A transfer ID cannot be empty.", nameof(transferId));
        if (source.WarehouseId == destination.WarehouseId)
            throw new InvalidOperationException("Source and destination warehouses must be different.");
        if (source.ProductId != destination.ProductId || source.ProductVariantId != destination.ProductVariantId)
            throw new InvalidOperationException("Stock transfers must involve the same product and variant.");

        var normalizedNow = InventoryAggregateRoot.EnsureUtc(utcNow);
        var normalizedReason = InventoryAggregateRoot.ValidateReason(reason);

        // Validate destination overflow before mutating source so neither aggregate is left half-updated.
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > source.AvailableQuantity)
            throw new InvalidOperationException("Insufficient available stock in the source warehouse.");
        _ = checked(destination.OnHandQuantity + quantity);

        var outbound = source.TransferOut(quantity, transferId, actor, normalizedReason, normalizedNow, defaultLowStockThreshold);
        var inbound = destination.TransferIn(quantity, transferId, actor, normalizedReason, normalizedNow);

        destination.RecordTransferredEvent(new StockTransferredDomainEvent(
            transferId,
            source.ProductId,
            source.ProductVariantId,
            source.WarehouseId,
            destination.WarehouseId,
            quantity,
            normalizedNow));

        return new(transferId, outbound, inbound);
    }
}
