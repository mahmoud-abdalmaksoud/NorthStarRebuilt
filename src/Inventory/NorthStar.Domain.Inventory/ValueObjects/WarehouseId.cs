namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct WarehouseId
{
    private WarehouseId(Guid value) => Value = value;

    public Guid Value { get; }
    public static WarehouseId New() => new(Guid.NewGuid());
    public static WarehouseId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("A warehouse ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
