using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Abstractions;

public interface IProductWriteRepository
{
    Task<Product?> GetForUpdateAsync(ProductId id, bool includeDeleted, CancellationToken cancellationToken);
    void Add(Product product);
    void Add(Brand brand);
    void Add(Category category);
    byte[] GetVersion(Product product);
    void SetExpectedVersion(Product product, byte[] version);
    Task<bool> ProductSkuExistsAsync(ProductSku sku, ProductId? exceptId, CancellationToken cancellationToken);
    Task<bool> VariantSkuExistsAsync(ProductVariantSku sku, ProductVariantId? exceptId, CancellationToken cancellationToken);
    Task<Brand?> FindBrandAsync(BrandId id, CancellationToken cancellationToken);
    Task<Category?> FindCategoryAsync(CategoryId id, CancellationToken cancellationToken);
}
