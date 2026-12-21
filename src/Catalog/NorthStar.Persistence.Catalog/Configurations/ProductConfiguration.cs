using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class ProductConfiguration : IEntityTypeConfiguration<Product>
{
    public void Configure(EntityTypeBuilder<Product> builder)
    {
        builder.ConfigureEntity(CatalogConverters.ProductId);
        builder.ToTable("Products", table =>
        {
            table.HasCheckConstraint("CK_Products_BasePrice", "[BasePrice] >= 0");
            table.HasCheckConstraint("CK_Products_DiscountPrice", "[DiscountPrice] IS NULL OR ([DiscountPrice] >= 0 AND [DiscountPrice] <= [BasePrice])");
            table.HasCheckConstraint("CK_Products_AverageRating", "[AverageRating] >= 0 AND [AverageRating] <= 5");
        });
        builder.Property(product => product.Name).HasConversion(name => name.Value, value => ProductName.From(value))
            .HasMaxLength(ProductName.MaxLength).IsRequired();
        builder.Property(product => product.Description).HasConversion(description => description.Value, value => ProductDescription.From(value))
            .HasMaxLength(ProductDescription.MaxLength).IsRequired();
        builder.Property(product => product.BasePrice).HasConversion(CatalogConverters.Price).HasPrecision(18, 2).IsRequired();
        builder.Property(product => product.DiscountPrice).HasConversion(CatalogConverters.Price).HasPrecision(18, 2).IsRequired(false);
        builder.Property(product => product.SKU).HasConversion(sku => sku.Value, value => ProductSku.From(value))
            .HasMaxLength(ProductSku.MaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(product => product.SKU).IsUnique();
        builder.Property(product => product.AverageRating).HasConversion(rating => rating.Value, value => ProductAverageRating.From(value))
            .HasPrecision(3, 2).IsRequired();
        builder.Property(product => product.IsActive).IsRequired();
        builder.Property(product => product.IsFeatured).IsRequired();
        builder.Property(product => product.IsDeleted).IsRequired();
        builder.Property(product => product.DeletedAt).HasConversion(CatalogConverters.UtcDateTime).HasPrecision(7);
        builder.Property(product => product.DeletedBy).IsRequired(false);
        builder.Property<byte[]>("RowVersion").IsRowVersion();
        builder.HasIndex(product => product.Name);
        builder.HasIndex(product => new { product.IsFeatured, product.CreatedAt, product.Id })
            .HasDatabaseName("IX_Products_IsFeatured_CreatedAt_Id_Active")
            .IsDescending(false, true, false)
            .HasFilter("[IsDeleted] = 0 AND [IsActive] = 1");
        builder.HasQueryFilter(CatalogQueryFilters.SoftDeletion, product => !product.IsDeleted);

        builder.Property<BrandId?>("BrandId").HasConversion(CatalogConverters.BrandId);
        builder.HasOne(product => product.Brand).WithMany().HasForeignKey("BrandId").OnDelete(DeleteBehavior.ClientNoAction);
        builder.Property<CategoryId?>("CategoryId").HasConversion(CatalogConverters.CategoryId);
        builder.HasOne(product => product.Category).WithMany().HasForeignKey("CategoryId").OnDelete(DeleteBehavior.ClientNoAction);

        builder.HasMany(product => product.Variants).WithOne().HasForeignKey(variant => variant.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(product => product.Variants).HasField("_variants").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(product => product.Images).WithOne().HasForeignKey(image => image.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(product => product.Images).HasField("_images").UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.HasMany(product => product.Reviews).WithOne().HasForeignKey(review => review.ProductId).OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(product => product.Reviews).HasField("_reviews").UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}
