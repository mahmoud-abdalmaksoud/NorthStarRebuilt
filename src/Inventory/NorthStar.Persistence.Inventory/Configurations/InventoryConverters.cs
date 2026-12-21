using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Persistence.Inventory.Configurations;

internal static class InventoryConverters
{
    internal static readonly ValueConverter<WarehouseId, Guid> WarehouseId =
        new(id => id.Value, value => Domain.Inventory.ValueObjects.WarehouseId.From(value));

    internal static readonly ValueConverter<InventoryItemId, Guid> InventoryItemId =
        new(id => id.Value, value => Domain.Inventory.ValueObjects.InventoryItemId.From(value));

    internal static readonly ValueConverter<StockMovementId, Guid> StockMovementId =
        new(id => id.Value, value => Domain.Inventory.ValueObjects.StockMovementId.From(value));

    internal static readonly ValueConverter<StockReservationId, Guid> StockReservationId =
        new(id => id.Value, value => Domain.Inventory.ValueObjects.StockReservationId.From(value));

    internal static readonly ValueConverter<StockReservationItemId, Guid> StockReservationItemId =
        new(id => id.Value, value => Domain.Inventory.ValueObjects.StockReservationItemId.From(value));

    internal static readonly ValueConverter<WarehouseCode, string> WarehouseCode =
        new(code => code.Value, value => Domain.Inventory.ValueObjects.WarehouseCode.From(value));

    internal static readonly ValueConverter<WarehouseName, string> WarehouseName =
        new(name => name.Value, value => Domain.Inventory.ValueObjects.WarehouseName.From(value));

    internal static readonly ValueConverter<StockActor, string> StockActor =
        new(actor => actor.Value, value => Domain.Inventory.ValueObjects.StockActor.From(value));

    internal static readonly ValueConverter<DateTime, DateTime> UtcDateTime =
        new(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

    internal static readonly ValueConverter<DateTime?, DateTime?> NullableUtcDateTime =
        new(value => value, value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null);
}
