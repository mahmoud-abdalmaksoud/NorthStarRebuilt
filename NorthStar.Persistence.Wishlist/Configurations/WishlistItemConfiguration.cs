using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Wishlist;

namespace NorthStar.Persistence.Wishlist.Configurations;

internal sealed class WishlistItemConfiguration : IEntityTypeConfiguration<WishlistItem>
{
    public void Configure(EntityTypeBuilder<WishlistItem> builder)
    {
        builder.ToTable("WishlistItems", table => table.HasCheckConstraint("CK_WishlistItems_ProductId",
            "[ProductId] <> '00000000-0000-0000-0000-000000000000'"));
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.WishlistId).HasConversion(id => id.Value, value => WishlistId.From(value));
        builder.Property(item => item.AddedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc)).HasPrecision(7);
        builder.HasIndex(item => item.ProductId);
        builder.HasIndex(item => new { item.WishlistId, item.ProductId }).IsUnique();
        builder.HasIndex(item => new { item.WishlistId, item.AddedAt, item.ProductId });
    }
}
