namespace NorthStar.Application.Wishlist;

internal static class WishlistErrors
{
    internal static readonly Error ProductNotFound = new("wishlist.product_not_found",
        "The product was not found.", ErrorKind.NotFound, "productId");

    internal static readonly Error ItemNotFound = new("wishlist.item_not_found",
        "The product is not saved in the wishlist.", ErrorKind.NotFound, "productId");

    internal static readonly Error AlreadySaved = Error.Conflict("wishlist.already_saved",
        "The product is already saved in the wishlist.", "productId");

    internal static Error CapacityReached(int maxItems) => Error.Conflict("wishlist.capacity_reached",
        $"The wishlist can contain up to {maxItems} products.");

    internal static readonly Error Concurrency = Error.Conflict("wishlist.concurrency",
        "The wishlist changed. Reload it before submitting another change.");
}
