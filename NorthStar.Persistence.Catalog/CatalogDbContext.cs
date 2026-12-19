using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using NorthStar.Persistence.Catalog.Outbox;

namespace NorthStar.Persistence.Catalog;

public sealed partial class CatalogDbContext(DbContextOptions<CatalogDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<ProductVariant> ProductVariants => Set<ProductVariant>();
    public DbSet<ProductImage> ProductImages => Set<ProductImage>();
    public DbSet<ProductReview> ProductReviews => Set<ProductReview>();
    public DbSet<Brand> Brands => Set<Brand>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<CatalogSearchOutboxMessage> SearchOutboxMessages => Set<CatalogSearchOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CatalogDbContext).Assembly);
        ConfigureReadModel(modelBuilder);
        modelBuilder.Entity<ProductVariant>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            variant => Products.Any(product => product.Id == variant.ProductId));
        modelBuilder.Entity<ProductImage>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            image => Products.Any(product => product.Id == image.ProductId));
        modelBuilder.Entity<ProductReview>().HasQueryFilter(CatalogQueryFilters.SoftDeletion,
            review => Products.Any(product => product.Id == review.ProductId));
        modelBuilder.SharedTypeEntity<Dictionary<string, object>>("ProductVariantImages")
            .HasQueryFilter(CatalogQueryFilters.SoftDeletion,
                link => Products.Any(product => product.Id == EF.Property<ProductId>(link, "ProductId")));
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RejectHardProductDeletion();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RejectHardProductDeletion();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void RejectHardProductDeletion()
    {
        if (ChangeTracker.Entries<Product>().Any(entry => entry.State == EntityState.Deleted))
            throw new InvalidOperationException("Physical product deletion is disabled. Use the soft-delete command.");
    }
}
