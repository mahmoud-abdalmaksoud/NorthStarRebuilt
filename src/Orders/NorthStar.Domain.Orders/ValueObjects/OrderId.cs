namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct OrderId
{
    private OrderId(Guid value) => Value = value;

    public Guid Value { get; }
    public static OrderId New() => new(Guid.NewGuid());
    public static OrderId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("An order ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
