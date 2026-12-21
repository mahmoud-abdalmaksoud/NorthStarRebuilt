using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class ProductImageConfiguration : IEntityTypeConfiguration<ProductImage>
{
    public void Configure(EntityTypeBuilder<ProductImage> builder)
    {
        builder.ConfigureEntity(CatalogConverters.ImageId);
        builder.ToTable("ProductImages", table =>
            table.HasCheckConstraint("CK_ProductImages_SortOrder", "[SortOrder] >= 0"));
        builder.Property(image => image.ProductId).HasConversion(CatalogConverters.ProductId);
        builder.HasAlternateKey(image => new { image.ProductId, image.Id });
        builder.Property(image => image.ImageUrl).HasConversion(url => url.Value, value => ProductImageUrl.From(value))
            .HasMaxLength(ProductImageUrl.MaxLength).IsRequired();
        builder.Property(image => image.IsMain).IsRequired();
        builder.Property(image => image.SortOrder).IsRequired();
        builder.HasIndex(image => new { image.ProductId, image.IsMain, image.SortOrder, image.Id })
            .HasDatabaseName("IX_ProductImages_ProductId_IsMain_SortOrder_Id")
            .IsDescending(false, true, false, false)
            .IncludeProperties(image => new { image.ImageUrl });
    }
}
