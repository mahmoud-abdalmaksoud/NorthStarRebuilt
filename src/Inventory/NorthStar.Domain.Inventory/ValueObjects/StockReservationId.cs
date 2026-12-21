namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct StockReservationId
{
    private StockReservationId(Guid value) => Value = value;

    public Guid Value { get; }
    public static StockReservationId New() => new(Guid.NewGuid());
    public static StockReservationId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("A stock reservation ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
