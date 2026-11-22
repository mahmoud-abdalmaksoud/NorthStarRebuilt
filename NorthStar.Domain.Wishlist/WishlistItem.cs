namespace NorthStar.Domain.Wishlist;

public sealed class WishlistItem
{
    private WishlistItem() { }

    internal WishlistItem(WishlistId wishlistId, Guid productId, DateTime addedAt)
    {
        Id = Guid.NewGuid();
        WishlistId = wishlistId;
        ProductId = productId;
        AddedAt = addedAt;
    }

    public Guid Id { get; private set; }
    public WishlistId WishlistId { get; private set; }
    public Guid ProductId { get; private set; }
    public DateTime AddedAt { get; private set; }
}
