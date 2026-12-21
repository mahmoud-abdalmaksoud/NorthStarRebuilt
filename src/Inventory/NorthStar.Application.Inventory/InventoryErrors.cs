namespace NorthStar.Application.Inventory;

public static class InventoryErrors
{
    public static readonly Error InsufficientStock = Error.Conflict(
        "inventory.insufficient_stock",
        "There is insufficient available stock to complete this operation.",
        "quantity");

    public static readonly Error InventoryItemNotFound = new(
        "inventory.item_not_found",
        "The inventory item was not found.",
        ErrorKind.NotFound);

    public static readonly Error ProductNotFound = new(
        "inventory.product_not_found",
        "The product was not found in the catalog.",
        ErrorKind.NotFound,
        "productId");

    public static readonly Error VariantNotFound = new(
        "inventory.variant_not_found",
        "The product variant was not found for this product.",
        ErrorKind.NotFound,
        "productVariantId");

    public static readonly Error VariantRequired = new(
        "inventory.variant_required",
        "This product is managed by variants. Specify a product variant ID.",
        ErrorKind.Validation,
        "productVariantId");

    public static readonly Error WarehouseNotFound = new(
        "inventory.warehouse_not_found",
        "The warehouse was not found.",
        ErrorKind.NotFound,
        "warehouseId");

    public static readonly Error WarehouseInactive = Error.Conflict(
        "inventory.warehouse_inactive",
        "The target warehouse is inactive and cannot accept this operation.",
        "warehouseId");

    public static readonly Error WarehouseCodeConflict = Error.Conflict(
        "inventory.warehouse_code_conflict",
        "A warehouse with this code already exists.",
        "code");

    public static readonly Error ReservationNotFound = new(
        "inventory.reservation_not_found",
        "The stock reservation was not found.",
        ErrorKind.NotFound,
        "reservationId");

    public static readonly Error ReservationAlreadyReleased = Error.Conflict(
        "inventory.reservation_already_released",
        "The stock reservation has already been released.");

    public static readonly Error ReservationAlreadyFulfilled = Error.Conflict(
        "inventory.reservation_already_fulfilled",
        "The stock reservation has already been fulfilled.");

    public static readonly Error ReservationExpired = Error.Conflict(
        "inventory.reservation_expired",
        "The stock reservation has already expired.");

    public static readonly Error DuplicateReservation = Error.Conflict(
        "inventory.duplicate_reservation",
        "An active or fulfilled stock reservation already exists for this order.",
        "orderId");

    public static readonly Error InvalidStockAdjustment = Error.Conflict(
        "inventory.invalid_stock_adjustment",
        "The stock adjustment would reduce on-hand quantity below the reserved quantity.",
        "quantityDelta");

    public static readonly Error InvalidStockTransfer = Error.Conflict(
        "inventory.invalid_stock_transfer",
        "The stock transfer request is invalid.");

    public static readonly Error StockOverflow = Error.Conflict(
        "inventory.stock_overflow",
        "The resulting stock quantity exceeds the maximum supported value.",
        "quantity");

    public static readonly Error ConcurrentModification = Error.Conflict(
        "inventory.concurrent_modification",
        "The inventory record was modified concurrently. Please retry the operation.");
}
