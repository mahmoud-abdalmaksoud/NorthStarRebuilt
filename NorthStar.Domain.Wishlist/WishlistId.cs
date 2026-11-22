namespace NorthStar.Domain.Wishlist;

public readonly record struct WishlistId
{
    private WishlistId(Guid value) => Value = value;

    public Guid Value { get; }
    public static WishlistId New() => new(Guid.NewGuid());
    public static WishlistId From(Guid value) => value != Guid.Empty
        ? new(value) : throw new ArgumentException("A wishlist ID cannot be empty.", nameof(value));
}
