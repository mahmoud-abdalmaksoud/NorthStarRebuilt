namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct InventoryItemId
{
    private InventoryItemId(Guid value) => Value = value;

    public Guid Value { get; }
    public static InventoryItemId New() => new(Guid.NewGuid());
    public static InventoryItemId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("An inventory item ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
