using Microsoft.EntityFrameworkCore;
using NorthStar.Persistence.Catalog.Configurations;
using NorthStar.Persistence.Catalog.ReadModel;

namespace NorthStar.Persistence.Catalog;

public sealed partial class CatalogDbContext
{
    internal DbSet<ProductRow> ProductRows => Set<ProductRow>();
    internal DbSet<VariantRow> VariantRows => Set<VariantRow>();
    internal DbSet<ImageRow> ImageRows => Set<ImageRow>();
    internal DbSet<ReviewRow> ReviewRows => Set<ReviewRow>();
    internal DbSet<VariantImageRow> VariantImageRows => Set<VariantImageRow>();
    internal DbSet<BrandRow> BrandRows => Set<BrandRow>();
    internal DbSet<CategoryRow> CategoryRows => Set<CategoryRow>();

    private void ConfigureReadModel(ModelBuilder model)
    {
        model.Entity<ProductRow>().HasNoKey().ToView("Products");
        model.Entity<VariantRow>().HasNoKey().ToView("ProductVariants");
        model.Entity<ImageRow>().HasNoKey().ToView("ProductImages");
        model.Entity<ReviewRow>().HasNoKey().ToView("ProductReviews");
        model.Entity<VariantImageRow>().HasNoKey().ToView("ProductVariantImages");
        model.Entity<BrandRow>().HasNoKey().ToView("Brands");
        model.Entity<CategoryRow>().HasNoKey().ToView("Categories");

        model.Entity<ProductRow>().Property(row => row.CreatedAt).HasConversion(CatalogConverters.UtcDateTime);
        model.Entity<ProductRow>().Property(row => row.UpdatedAt).HasConversion(CatalogConverters.UtcDateTime);
        model.Entity<ProductRow>().Property(row => row.DeletedAt).HasConversion(CatalogConverters.UtcDateTime);
        model.Entity<ProductRow>().Property(row => row.BasePrice).HasPrecision(18, 2);
        model.Entity<ProductRow>().Property(row => row.DiscountPrice).HasPrecision(18, 2);
        model.Entity<ProductRow>().Property(row => row.AverageRating).HasPrecision(3, 2);
        model.Entity<ProductRow>().Property(row => row.SKU).HasMaxLength(50).IsUnicode(false);
        model.Entity<VariantRow>().Property(row => row.PriceOverride).HasPrecision(18, 2);
        model.Entity<ReviewRow>().Property(row => row.CreatedAt).HasConversion(CatalogConverters.UtcDateTime);

        model.Entity<ProductRow>().HasQueryFilter(CatalogQueryFilters.SoftDeletion, row => !row.IsDeleted);
        model.Entity<VariantRow>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            row => ProductRows.Any(product => product.Id == row.ProductId));
        model.Entity<ImageRow>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            row => ProductRows.Any(product => product.Id == row.ProductId));
        model.Entity<ReviewRow>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            row => ProductRows.Any(product => product.Id == row.ProductId));
        model.Entity<VariantImageRow>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            row => ProductRows.Any(product => product.Id == row.ProductId));
    }
}
