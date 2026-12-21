namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct StockMovementId
{
    private StockMovementId(Guid value) => Value = value;

    public Guid Value { get; }
    public static StockMovementId New() => new(Guid.NewGuid());
    public static StockMovementId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("A stock movement ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
