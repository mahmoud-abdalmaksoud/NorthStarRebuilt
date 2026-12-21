using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Wishlist;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Persistence.Wishlist.Configurations;

internal sealed class WishlistConfiguration : IEntityTypeConfiguration<SavedWishlist>
{
    public void Configure(EntityTypeBuilder<SavedWishlist> builder)
    {
        builder.ToTable("Wishlists");
        builder.HasKey(wishlist => wishlist.Id);
        builder.Property(wishlist => wishlist.Id)
            .HasConversion(id => id.Value, value => WishlistId.From(value)).ValueGeneratedNever();
        builder.Property(wishlist => wishlist.CustomerId).IsRequired()
            .HasMaxLength(SavedWishlist.CustomerIdMaxLength).UseCollation("Latin1_General_100_BIN2");
        builder.HasIndex(wishlist => wishlist.CustomerId).IsUnique();
        builder.Property(wishlist => wishlist.CreatedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc)).HasPrecision(7);
        builder.Property(wishlist => wishlist.UpdatedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value!.Value, DateTimeKind.Utc)).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasMany(wishlist => wishlist.Items).WithOne().HasForeignKey(item => item.WishlistId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(wishlist => wishlist.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
