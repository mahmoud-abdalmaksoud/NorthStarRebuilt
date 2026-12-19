using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class ProductVariantConfiguration : IEntityTypeConfiguration<ProductVariant>
{
    public void Configure(EntityTypeBuilder<ProductVariant> builder)
    {
        builder.ConfigureEntity(CatalogConverters.VariantId);
        builder.ToTable("ProductVariants", table =>
        {
            table.HasCheckConstraint("CK_ProductVariants_StockQuantity", "[StockQuantity] >= 0");
            table.HasCheckConstraint("CK_ProductVariants_PriceOverride", "[PriceOverride] IS NULL OR [PriceOverride] >= 0");
        });
        builder.Property(variant => variant.ProductId).HasConversion(CatalogConverters.ProductId);
        builder.HasAlternateKey(variant => new { variant.ProductId, variant.Id });
        builder.Property(variant => variant.Size).HasConversion(size => size.Value, value => ProductVariantSize.From(value))
            .HasMaxLength(ProductVariantSize.MaxLength).IsRequired();
        builder.Property(variant => variant.Color).HasConversion(color => color.Value, value => ProductVariantColor.From(value))
            .HasMaxLength(ProductVariantColor.MaxLength).IsRequired();
        builder.Property(variant => variant.VariantSKU).HasConversion(sku => sku.Value, value => ProductVariantSku.From(value))
            .HasMaxLength(ProductVariantSku.MaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(variant => variant.VariantSKU).IsUnique();
        builder.Property(variant => variant.StockQuantity).HasConversion(stock => stock.Value, value => ProductVariantStockQuantity.From(value)).IsRequired();
        builder.Property(variant => variant.PriceOverride).HasConversion(CatalogConverters.Price).HasPrecision(18, 2).IsRequired(false);
        builder.Property(variant => variant.IsActive).IsRequired();
        builder.HasIndex(variant => variant.ProductId)
            .HasDatabaseName("IX_ProductVariants_ProductId_InStock")
            .HasFilter("[IsActive] = 1 AND [StockQuantity] > 0");

        builder.HasMany(variant => variant.VariantImages).WithMany()
            .UsingEntity<Dictionary<string, object>>(
                "ProductVariantImages",
                image => image.HasOne<ProductImage>().WithMany()
                    .HasForeignKey("ProductId", "ProductImageId")
                    .HasPrincipalKey(nameof(ProductImage.ProductId), nameof(ProductImage.Id))
                    .OnDelete(DeleteBehavior.ClientCascade),
                variant => variant.HasOne<ProductVariant>().WithMany()
                    .HasForeignKey("ProductId", "ProductVariantId")
                    .HasPrincipalKey(nameof(ProductVariant.ProductId), nameof(ProductVariant.Id))
                    .OnDelete(DeleteBehavior.Cascade),
                join =>
                {
                    join.ToTable("ProductVariantImages");
                    join.IndexerProperty<ProductId>("ProductId").HasConversion(CatalogConverters.ProductId);
                    join.IndexerProperty<ProductVariantId>("ProductVariantId").HasConversion(CatalogConverters.VariantId);
                    join.IndexerProperty<ProductImageId>("ProductImageId").HasConversion(CatalogConverters.ImageId);
                    join.HasKey("ProductId", "ProductVariantId", "ProductImageId");
                });
        builder.Navigation(variant => variant.VariantImages).HasField("_variantImages").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
