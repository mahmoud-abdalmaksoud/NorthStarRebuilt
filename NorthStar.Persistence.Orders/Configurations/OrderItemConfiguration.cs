using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class OrderItemConfiguration : IEntityTypeConfiguration<OrderItem>
{
    public void Configure(EntityTypeBuilder<OrderItem> builder)
    {
        builder.ToTable("OrderItems", table =>
        {
            table.HasCheckConstraint("CK_OrderItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_OrderItems_Quantity", "[Quantity] > 0");
            table.HasCheckConstraint("CK_OrderItems_Amounts", "[UnitPrice] >= 0 AND [LineTotal] >= 0");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasConversion(OrderConverters.OrderItemId).ValueGeneratedNever();
        builder.Property(i => i.OrderId).HasConversion(OrderConverters.OrderId).IsRequired();
        builder.Property(i => i.ProductId).IsRequired();
        builder.Property(i => i.ProductVariantId);
        builder.Property(i => i.ProductName).HasMaxLength(ProductSnapshot.ProductNameMaxLength).IsRequired();
        builder.Property(i => i.ProductSku).HasMaxLength(ProductSnapshot.SkuMaxLength).IsUnicode(false).IsRequired();
        builder.Property(i => i.VariantSku).HasMaxLength(ProductSnapshot.SkuMaxLength).IsUnicode(false);
        builder.Property(i => i.Size).HasColumnName("VariantSize").HasMaxLength(ProductSnapshot.VariantAttributeMaxLength);
        builder.Property(i => i.Color).HasColumnName("VariantColor").HasMaxLength(ProductSnapshot.ColorMaxLength);
        builder.Property(i => i.ImageUrl).HasMaxLength(ProductSnapshot.ImageUrlMaxLength);
        builder.Property(i => i.CategoryId);
        builder.Property(i => i.CategoryName).HasMaxLength(ProductSnapshot.CategoryNameMaxLength);
        builder.Property(i => i.Currency).HasConversion(OrderConverters.Currency)
            .HasMaxLength(Currency.CodeLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(i => i.Quantity).IsRequired();

        builder.Property<decimal>(OrderItem.UnitPriceFieldName).HasColumnName("UnitPrice").HasPrecision(18, 2).IsRequired();
        builder.Property<decimal>(OrderItem.LineTotalFieldName).HasColumnName("LineTotal").HasPrecision(18, 2).IsRequired();

        builder.HasIndex(i => new { i.OrderId, i.ProductId }, "UX_OrderItems_Order_Product_NoVariant")
            .IsUnique()
            .HasFilter("[ProductVariantId] IS NULL");

        builder.HasIndex(i => new { i.OrderId, i.ProductId, i.ProductVariantId }, "UX_OrderItems_Order_Product_Variant")
            .IsUnique()
            .HasFilter("[ProductVariantId] IS NOT NULL");

        builder.HasIndex(i => i.OrderId, "IX_OrderItems_OrderId");

        builder.Ignore(i => i.Product);
        builder.Ignore(i => i.UnitPrice);
        builder.Ignore(i => i.LineTotal);
    }
}
