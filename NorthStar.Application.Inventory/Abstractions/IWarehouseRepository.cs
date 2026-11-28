using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Abstractions;

public interface IWarehouseRepository
{
    Task<Warehouse?> GetByIdAsync(WarehouseId id, CancellationToken cancellationToken);
    Task<Warehouse?> GetForUpdateAsync(WarehouseId id, CancellationToken cancellationToken);
    Task<bool> ExistsByCodeAsync(WarehouseCode code, WarehouseId? excludeId, CancellationToken cancellationToken);
    Task<IReadOnlyDictionary<WarehouseId, Warehouse>> GetByIdsAsync(IReadOnlyCollection<WarehouseId> ids, CancellationToken cancellationToken);
    void Add(Warehouse warehouse);
}
