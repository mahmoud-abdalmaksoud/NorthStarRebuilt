using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Inventory.Tests;

public sealed class WarehouseAndValueObjectTests
{
    private static readonly DateTime Now = new(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TypedIds_RejectEmptyGuid()
    {
        Assert.Throws<ArgumentException>(() => WarehouseId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => InventoryItemId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => StockMovementId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => StockReservationId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => StockReservationItemId.From(Guid.Empty));
    }

    [Fact]
    public void WarehouseCode_NormalizesAndValidates()
    {
        var code = WarehouseCode.From("  wh-cai_01 ");
        Assert.Equal("WH-CAI_01", code.Value);

        Assert.Throws<ArgumentOutOfRangeException>(() => WarehouseCode.From("A"));
        Assert.Throws<ArgumentException>(() => WarehouseCode.From("WH 01"));
    }

    [Fact]
    public void Warehouse_LifecycleAndMonotonicTimestamps()
    {
        var location = WarehouseLocation.Create("12 Nile St", "Cairo", "Egypt", "Cairo", "11511");
        var warehouse = Warehouse.Create(WarehouseId.New(), WarehouseCode.From("wh-01"),
            WarehouseName.From("Main Hub"), location, Now);

        Assert.True(warehouse.IsActive);
        Assert.Equal("WH-01", warehouse.Code.Value);
        Assert.Equal("Main Hub", warehouse.Name.Value);
        Assert.Null(warehouse.UpdatedAt);

        warehouse.Deactivate(Now);
        Assert.False(warehouse.IsActive);
        Assert.NotNull(warehouse.UpdatedAt);
        Assert.True(warehouse.UpdatedAt > warehouse.CreatedAt);

        var afterDeactivate = warehouse.UpdatedAt!.Value;
        warehouse.Deactivate(Now); // Idempotent
        Assert.Equal(afterDeactivate, warehouse.UpdatedAt);

        warehouse.Activate(Now);
        Assert.True(warehouse.IsActive);
        Assert.True(warehouse.UpdatedAt > afterDeactivate);

        var updatedLocation = WarehouseLocation.Create("44 Harbor Rd", "Alexandria", "Egypt");
        warehouse.Update(WarehouseCode.From("wh-02"), WarehouseName.From("Coastal Hub"), updatedLocation, Now.AddMinutes(5));
        Assert.Equal("WH-02", warehouse.Code.Value);
        Assert.Equal("Coastal Hub", warehouse.Name.Value);
        Assert.Equal("Alexandria", warehouse.Location.City);
        Assert.Null(warehouse.Location.StateOrProvince);
    }
}
