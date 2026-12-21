using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Wishlist.Abstractions;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Persistence.Wishlist.Application;

internal sealed class WishlistRepository(WishlistDbContext context) : IWishlistRepository
{
    public Task<SavedWishlist?> GetForUpdateAsync(string customerId, CancellationToken cancellationToken) =>
        context.Wishlists.Include(wishlist => wishlist.Items)
            .SingleOrDefaultAsync(wishlist => wishlist.CustomerId == customerId, cancellationToken);

    public async Task<WishlistPage> GetPageAsync(string customerId, int page, int pageSize, bool descending,
        CancellationToken cancellationToken)
    {
        var summary = await context.Wishlists.Where(wishlist => wishlist.CustomerId == customerId)
            .Select(wishlist => new { wishlist.Id, TotalCount = wishlist.Items.Count })
            .SingleOrDefaultAsync(cancellationToken);
        if (summary is null)
            return new(null, [], 0);

        var items = context.Items.Where(item => item.WishlistId == summary.Id);
        var ordered = descending
            ? items.OrderByDescending(item => item.AddedAt).ThenByDescending(item => item.ProductId)
            : items.OrderBy(item => item.AddedAt).ThenBy(item => item.ProductId);
        var result = await ordered.Skip(checked((page - 1) * pageSize)).Take(pageSize)
            .Select(item => new SavedWishlistItem(item.ProductId, item.AddedAt)).ToArrayAsync(cancellationToken);
        return new(summary.Id.Value, result, summary.TotalCount);
    }

    public Task<bool> ContainsAsync(string customerId, Guid productId, CancellationToken cancellationToken) =>
        context.Wishlists.AnyAsync(wishlist => wishlist.CustomerId == customerId &&
            wishlist.Items.Any(item => item.ProductId == productId), cancellationToken);

    public void Add(SavedWishlist wishlist) => context.Wishlists.Add(wishlist);
}
