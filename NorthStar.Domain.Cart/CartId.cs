namespace NorthStar.Domain.Cart;

public readonly record struct CartId
{
    private CartId(Guid value) => Value = value;

    public Guid Value { get; }
    public static CartId New() => new(Guid.NewGuid());
    public static CartId From(Guid value) => value != Guid.Empty
        ? new(value) : throw new ArgumentException("A cart ID cannot be empty.", nameof(value));
}
