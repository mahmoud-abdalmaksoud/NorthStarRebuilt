using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

public sealed class StockReservationItem
{
    private StockReservationItem()
    {
    }

    internal StockReservationItem(
        StockReservationItemId id,
        StockReservationId reservationId,
        InventoryItemId inventoryItemId,
        Guid productId,
        Guid? productVariantId,
        WarehouseId warehouseId,
        int quantity)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        if (productVariantId == Guid.Empty)
            throw new ArgumentException("A product variant ID cannot be empty.", nameof(productVariantId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        Id = StockReservationItemId.From(id.Value);
        ReservationId = StockReservationId.From(reservationId.Value);
        InventoryItemId = InventoryItemId.From(inventoryItemId.Value);
        ProductId = productId;
        ProductVariantId = productVariantId;
        WarehouseId = WarehouseId.From(warehouseId.Value);
        Quantity = quantity;
    }

    public StockReservationItemId Id { get; private set; }
    public StockReservationId ReservationId { get; private set; }
    public InventoryItemId InventoryItemId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid? ProductVariantId { get; private set; }
    public WarehouseId WarehouseId { get; private set; }
    public int Quantity { get; private set; }
}
