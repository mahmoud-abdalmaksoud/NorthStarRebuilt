using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Cart;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Persistence.Cart.Configurations;

internal sealed class CartConfiguration : IEntityTypeConfiguration<ShoppingCart>
{
    public void Configure(EntityTypeBuilder<ShoppingCart> builder)
    {
        builder.ToTable("Carts");
        builder.HasKey(cart => cart.Id);
        builder.Property(cart => cart.Id).HasConversion(id => id.Value, value => CartId.From(value)).ValueGeneratedNever();
        builder.Property(cart => cart.UserId).IsRequired().HasMaxLength(128).UseCollation("Latin1_General_100_BIN2");
        builder.HasIndex(cart => cart.UserId).IsUnique();
        builder.Property(cart => cart.CreatedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc)).HasPrecision(7);
        builder.Property(cart => cart.UpdatedAt)
            .HasConversion(value => value, value => DateTime.SpecifyKind(value!.Value, DateTimeKind.Utc)).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder.HasMany(cart => cart.Items).WithOne().HasForeignKey(item => item.CartId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(cart => cart.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(cart => cart.Total);
    }
}
