namespace NorthStar.Api.Wishlist.Contracts;

public sealed class AddWishlistItemRequest
{
    public required Guid ProductId { get; init; }
}
