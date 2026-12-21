using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class CategoryConfiguration : IEntityTypeConfiguration<Category>
{
    public void Configure(EntityTypeBuilder<Category> builder)
    {
        builder.ConfigureEntity(CatalogConverters.CategoryId);
        builder.ToTable("Categories", table =>
            table.HasCheckConstraint("CK_Categories_Parent", "[ParentCategoryId] IS NULL OR [ParentCategoryId] <> [Id]"));
        builder.Property(category => category.Name).HasConversion(name => name.Value, value => CategoryName.From(value))
            .HasMaxLength(CategoryName.MaxLength).IsRequired();
        builder.Property(category => category.ImageUrl)
            .HasConversion(
                url => url.HasValue ? url.Value.Value : null,
                value => string.IsNullOrWhiteSpace(value) ? (ProductImageUrl?)null : ProductImageUrl.From(value))
            .HasMaxLength(ProductImageUrl.MaxLength)
            .IsRequired(false);
        builder.Property(category => category.IsVisible).HasDefaultValue(true).IsRequired();
        builder.Property(category => category.IsArchived).HasDefaultValue(false).IsRequired();
        builder.Property(category => category.ArchivedAt).IsRequired(false);
        builder.Property(category => category.IsActive).IsRequired();
        builder.Property(category => category.ParentCategoryId).HasConversion(CatalogConverters.CategoryId).IsRequired(false);
        builder.Property<byte[]>("RowVersion").IsRowVersion();
        builder.HasOne(category => category.ParentCategory).WithMany().HasForeignKey(category => category.ParentCategoryId)
            .OnDelete(DeleteBehavior.ClientNoAction);
    }
}
