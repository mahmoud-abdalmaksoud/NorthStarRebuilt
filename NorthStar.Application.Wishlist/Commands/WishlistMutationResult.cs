namespace NorthStar.Application.Wishlist.Commands;

public sealed record WishlistMutationResult(Guid? WishlistId, Guid? ProductId);
