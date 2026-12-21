using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Wishlist.Entities;

namespace NorthStar.Persistence.Wishlist.Configurations;

internal sealed class WishlistActivityEventConfiguration : IEntityTypeConfiguration<WishlistActivityEvent>
{
    public void Configure(EntityTypeBuilder<WishlistActivityEvent> builder)
    {
        builder.ToTable("WishlistActivityEvents", table =>
            table.HasCheckConstraint("CK_WishlistActivityEvents_EventType", "[EventType] IN ('Added', 'Removed')"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.EventType).HasMaxLength(16).IsUnicode(false).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasPrecision(7).IsRequired();
        builder.Property(x => x.LocalBusinessDate).IsRequired();

        builder.HasIndex(x => new { x.OccurredAtUtc, x.ProductId }, "IX_WishlistActivityEvents_Occurred_Product");
        builder.HasIndex(x => new { x.ProductId, x.EventType, x.OccurredAtUtc }, "IX_WishlistActivityEvents_Product_Type_Occurred");
    }
}

internal sealed class WishlistCoverageMetadataConfiguration : IEntityTypeConfiguration<WishlistCoverageMetadata>
{
    public void Configure(EntityTypeBuilder<WishlistCoverageMetadata> builder)
    {
        builder.ToTable("WishlistCoverageMetadata");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ActivityTrackingStartedAtUtc).HasPrecision(7).IsRequired();
    }
}
