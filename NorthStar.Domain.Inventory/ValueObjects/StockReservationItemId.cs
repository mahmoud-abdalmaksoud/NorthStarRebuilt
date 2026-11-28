namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct StockReservationItemId
{
    private StockReservationItemId(Guid value) => Value = value;

    public Guid Value { get; }
    public static StockReservationItemId New() => new(Guid.NewGuid());
    public static StockReservationItemId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("A stock reservation item ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
