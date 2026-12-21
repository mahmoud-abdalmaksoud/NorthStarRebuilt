using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Abstractions;

public interface IInventoryItemRepository
{
    Task<InventoryItem?> GetByIdForUpdateAsync(InventoryItemId id, CancellationToken cancellationToken);
    Task<InventoryItem?> GetByKeyForUpdateAsync(Guid productId, Guid? productVariantId, WarehouseId warehouseId, CancellationToken cancellationToken);
    Task<IReadOnlyList<InventoryItem>> GetByIdsForUpdateAsync(IReadOnlyCollection<InventoryItemId> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Finds the active-warehouse stock record with the highest available quantity that can satisfy the requested quantity.
    /// Returns null if no single active warehouse has sufficient stock.
    /// </summary>
    Task<InventoryItem?> FindBestAvailableForUpdateAsync(Guid productId, Guid? productVariantId, int requiredQuantity, CancellationToken cancellationToken);

    void Add(InventoryItem item);
}
