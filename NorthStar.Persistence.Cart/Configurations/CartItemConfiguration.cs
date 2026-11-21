using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Cart;

namespace NorthStar.Persistence.Cart.Configurations;

internal sealed class CartItemConfiguration : IEntityTypeConfiguration<CartItem>
{
    public void Configure(EntityTypeBuilder<CartItem> builder)
    {
        builder.ToTable("CartItems", table =>
        {
            table.HasCheckConstraint("CK_CartItems_Quantity", "[Quantity] > 0");
            table.HasCheckConstraint("CK_CartItems_UnitPrice", "[UnitPrice] >= 0");
            table.HasCheckConstraint("CK_CartItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_CartItems_VariantId", "[VariantId] <> '00000000-0000-0000-0000-000000000000'");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasConversion(id => id.Value, value => CartItemId.From(value)).ValueGeneratedNever();
        builder.Property(item => item.CartId).HasConversion(id => id.Value, value => CartId.From(value));
        builder.Property(item => item.UnitPrice).HasPrecision(18, 2);
        builder.HasIndex(item => new { item.CartId, item.ProductId }).IsUnique();
        builder.Ignore(item => item.Subtotal);
    }
}
