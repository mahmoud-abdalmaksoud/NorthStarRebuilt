using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Application.Inventory.Abstractions;

public interface IInventoryReadRepository
{
    Task<InventoryPagedResult<WarehouseDto>> GetWarehousesAsync(WarehouseSearch search, CancellationToken cancellationToken);
    Task<WarehouseDto?> GetWarehouseByIdAsync(Guid warehouseId, CancellationToken cancellationToken);

    Task<InventoryPagedResult<InventoryItemDto>> GetInventoryItemsAsync(InventoryItemSearch search, CancellationToken cancellationToken);
    Task<ProductInventoryDto> GetInventoryByProductAsync(Guid productId, Guid? productVariantId, CancellationToken cancellationToken);
    Task<InventoryPagedResult<InventoryItemDto>> GetInventoryByWarehouseAsync(Guid warehouseId, int page, int pageSize, CancellationToken cancellationToken);

    Task<ProductAvailabilityDto> GetProductAvailabilityAsync(Guid productId, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<Contracts.ProductStockKey, Contracts.ProductStockAvailability>> GetBatchAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken);

    Task<InventoryPagedResult<StockMovementDto>> GetStockMovementsAsync(StockMovementSearch search, CancellationToken cancellationToken);
    Task<InventoryPagedResult<LowStockItemDto>> GetLowStockItemsAsync(LowStockSearch search, int defaultThreshold, CancellationToken cancellationToken);
    Task<InventoryPagedResult<InventoryItemDto>> GetOutOfStockItemsAsync(OutOfStockSearch search, CancellationToken cancellationToken);

    Task<ReservationDto?> GetReservationByIdAsync(Guid reservationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<ReservationDto>> GetReservationsByOrderAsync(Guid orderId, CancellationToken cancellationToken);
    Task<InventoryPagedResult<ReservationDto>> GetActiveReservationsAsync(ActiveReservationSearch search, CancellationToken cancellationToken);
}
