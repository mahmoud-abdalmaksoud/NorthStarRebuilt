using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Wishlist;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Persistence.Wishlist;

public sealed class WishlistDbContext(DbContextOptions<WishlistDbContext> options) : DbContext(options)
{
    public DbSet<SavedWishlist> Wishlists => Set<SavedWishlist>();
    internal DbSet<WishlistItem> Items => Set<WishlistItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("wishlist");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WishlistDbContext).Assembly);
    }
}
