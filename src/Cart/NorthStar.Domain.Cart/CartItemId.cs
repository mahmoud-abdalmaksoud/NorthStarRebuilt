namespace NorthStar.Domain.Cart;

public readonly record struct CartItemId
{
    private CartItemId(Guid value) => Value = value;

    public Guid Value { get; }
    public static CartItemId New() => new(Guid.NewGuid());
    public static CartItemId From(Guid value) => value != Guid.Empty
        ? new(value) : throw new ArgumentException("A cart item ID cannot be empty.", nameof(value));
}
