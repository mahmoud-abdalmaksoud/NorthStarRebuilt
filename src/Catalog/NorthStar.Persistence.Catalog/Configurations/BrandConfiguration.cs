using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class BrandConfiguration : IEntityTypeConfiguration<Brand>
{
    public void Configure(EntityTypeBuilder<Brand> builder)
    {
        builder.ConfigureEntity(CatalogConverters.BrandId);
        builder.ToTable("Brands");
        builder.Property(brand => brand.Name).HasConversion(name => name.Value, value => BrandName.From(value))
            .HasMaxLength(BrandName.MaxLength).IsRequired();
        builder.Property(brand => brand.IsActive).IsRequired();
    }
}
