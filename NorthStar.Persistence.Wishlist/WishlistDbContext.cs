using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Wishlist;
using NorthStar.Persistence.Wishlist.Entities;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Persistence.Wishlist;

public sealed class WishlistDbContext(
    DbContextOptions<WishlistDbContext> options,
    TimeProvider? timeProvider = null) : DbContext(options)
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public DbSet<SavedWishlist> Wishlists => Set<SavedWishlist>();
    internal DbSet<WishlistItem> Items => Set<WishlistItem>();
    public DbSet<WishlistActivityEvent> ActivityEvents => Set<WishlistActivityEvent>();
    public DbSet<WishlistCoverageMetadata> CoverageMetadata => Set<WishlistCoverageMetadata>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("wishlist");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(WishlistDbContext).Assembly);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StageWishlistActivityEvents();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StageWishlistActivityEvents();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StageWishlistActivityEvents()
    {
        var itemChanges = ChangeTracker.Entries<WishlistItem>()
            .Where(e => e.State is EntityState.Added or EntityState.Deleted)
            .Select(e => new { e.Entity.ProductId, IsAdded = e.State == EntityState.Added })
            .ToArray();

        if (itemChanges.Length == 0)
            return;

        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var businessDate = DateOnly.FromDateTime(utcNow);

        foreach (var change in itemChanges)
        {
            ActivityEvents.Add(new WishlistActivityEvent
            {
                Id = Guid.CreateVersion7(),
                ProductId = change.ProductId,
                EventType = change.IsAdded ? "Added" : "Removed",
                OccurredAtUtc = utcNow,
                LocalBusinessDate = businessDate
            });
        }
    }
}
