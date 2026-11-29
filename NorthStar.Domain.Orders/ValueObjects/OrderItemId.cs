namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct OrderItemId
{
    private OrderItemId(Guid value) => Value = value;

    public Guid Value { get; }
    public static OrderItemId New() => new(Guid.NewGuid());
    public static OrderItemId From(Guid value) => value != Guid.Empty
        ? new(value)
        : throw new ArgumentException("An order item ID cannot be empty.", nameof(value));

    public override string ToString() => Value.ToString();
}
