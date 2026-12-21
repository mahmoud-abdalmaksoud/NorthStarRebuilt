using NorthStar.Domain.Inventory.Common;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Domain.Inventory;

public sealed class Warehouse : InventoryAggregateRoot
{
    private Warehouse()
    {
        Location = null!;
    }

    private Warehouse(WarehouseId id, WarehouseCode code, WarehouseName name,
        WarehouseLocation location, DateTime utcNow)
    {
        Id = WarehouseId.From(id.Value);
        Code = WarehouseCode.From(code.Value);
        Name = WarehouseName.From(name.Value);
        Location = location ?? throw new ArgumentNullException(nameof(location));
        IsActive = true;
        CreatedAt = EnsureUtc(utcNow);
    }

    public WarehouseId Id { get; private set; }
    public WarehouseCode Code { get; private set; }
    public WarehouseName Name { get; private set; }
    public WarehouseLocation Location { get; private set; }
    public bool IsActive { get; private set; }

    public static Warehouse Create(WarehouseId id, WarehouseCode code, WarehouseName name,
        WarehouseLocation location, DateTime utcNow) =>
        new(id, code, name, location, utcNow);

    public void Update(WarehouseCode code, WarehouseName name, WarehouseLocation location, DateTime utcNow)
    {
        Code = WarehouseCode.From(code.Value);
        Name = WarehouseName.From(name.Value);
        Location = location ?? throw new ArgumentNullException(nameof(location));
        Touch(utcNow);
    }

    public void Activate(DateTime utcNow)
    {
        if (IsActive) return;
        IsActive = true;
        Touch(utcNow);
    }

    public void Deactivate(DateTime utcNow)
    {
        if (!IsActive) return;
        IsActive = false;
        Touch(utcNow);
    }
}
