using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Application.Wishlist.Abstractions;

public interface IWishlistRepository
{
    Task<SavedWishlist?> GetForUpdateAsync(string customerId, CancellationToken cancellationToken);
    Task<WishlistPage> GetPageAsync(string customerId, int page, int pageSize, bool descending,
        CancellationToken cancellationToken);
    Task<bool> ContainsAsync(string customerId, Guid productId, CancellationToken cancellationToken);
    void Add(SavedWishlist wishlist);
}

public sealed record WishlistPage(Guid? Id, IReadOnlyList<SavedWishlistItem> Items, int TotalCount);
public sealed record SavedWishlistItem(Guid ProductId, DateTime AddedAt);
