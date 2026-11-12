using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Application;

internal sealed class ProductWriteRepository(CatalogDbContext context) : IProductWriteRepository
{
    public Task<Product?> GetForUpdateAsync(ProductId id, bool includeDeleted, CancellationToken cancellationToken)
    {
        IQueryable<Product> query = context.Products;
        if (includeDeleted) query = query.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion]);
        return query
            .Include(product => product.Variants).ThenInclude(variant => variant.VariantImages)
            .Include(product => product.Images)
            .Include(product => product.Reviews)
            .Include(product => product.Brand)
            .Include(product => product.Category)
            .AsSplitQuery()
            .SingleOrDefaultAsync(product => product.Id == id, cancellationToken);
    }

    public void Add(Product product) => context.Products.Add(product);
    public void Add(Brand brand) => context.Brands.Add(brand);
    public void Add(Category category) => context.Categories.Add(category);
    public byte[] GetVersion(Product product) => context.Entry(product).Property<byte[]>("RowVersion").CurrentValue!.ToArray();

    public void SetExpectedVersion(Product product, byte[] version)
    {
        context.Entry(product).Property<byte[]>("RowVersion").OriginalValue = version.ToArray();
        // Even a child-only operation must check and advance the aggregate's version.
        context.Entry(product).Property(item => item.UpdatedAt).IsModified = true;
    }

    public Task<bool> ProductSkuExistsAsync(ProductSku sku, ProductId? exceptId, CancellationToken cancellationToken) =>
        context.Products.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion])
            .AnyAsync(product => product.SKU == sku && (!exceptId.HasValue || product.Id != exceptId.Value), cancellationToken);

    public Task<bool> VariantSkuExistsAsync(ProductVariantSku sku, ProductVariantId? exceptId, CancellationToken cancellationToken) =>
        context.ProductVariants.IgnoreQueryFilters([CatalogQueryFilters.SoftDeletion])
            .AnyAsync(variant => variant.VariantSKU == sku && (!exceptId.HasValue || variant.Id != exceptId.Value), cancellationToken);

    public Task<Brand?> FindBrandAsync(BrandId id, CancellationToken cancellationToken) =>
        context.Brands.SingleOrDefaultAsync(brand => brand.Id == id, cancellationToken);

    public Task<Category?> FindCategoryAsync(CategoryId id, CancellationToken cancellationToken) =>
        context.Categories.SingleOrDefaultAsync(category => category.Id == id, cancellationToken);
}
