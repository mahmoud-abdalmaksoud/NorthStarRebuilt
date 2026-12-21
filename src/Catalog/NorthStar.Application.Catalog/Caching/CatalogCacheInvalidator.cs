using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Caching;

/// <summary>
/// Catalog-owned post-commit cache invalidation service.
/// Must ONLY be invoked after the originating SQL Server transaction has committed successfully.
/// </summary>
public interface ICatalogCacheInvalidator
{
    Task InvalidateProductAsync(Guid productId, string reason, CancellationToken cancellationToken = default);
    Task InvalidateBrandsAsync(string reason, CancellationToken cancellationToken = default);
    Task InvalidateCategoriesAsync(string reason, CancellationToken cancellationToken = default);
}

public sealed class NullCatalogCacheInvalidator : ICatalogCacheInvalidator
{
    public static NullCatalogCacheInvalidator Instance { get; } = new();

    private NullCatalogCacheInvalidator()
    {
    }

    public Task InvalidateProductAsync(Guid productId, string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateBrandsAsync(string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task InvalidateCategoriesAsync(string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public sealed class CatalogCacheInvalidator(IApplicationCache cache) : ICatalogCacheInvalidator
{
    public async Task InvalidateProductAsync(Guid productId, string reason, CancellationToken cancellationToken = default)
    {
        await cache.RemoveAsync(
            CatalogCacheConventions.Keys.ProductDetails(productId),
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);

        await cache.RemoveByTagsAsync(
            [
                CatalogCacheConventions.Tags.Product(productId),
                CatalogCacheConventions.Tags.Products
            ],
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);
    }

    public async Task InvalidateBrandsAsync(string reason, CancellationToken cancellationToken = default)
    {
        await cache.RemoveAsync(
            CatalogCacheConventions.Keys.Brands,
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);

        await cache.RemoveByTagsAsync(
            [
                CatalogCacheConventions.Tags.Brands,
                CatalogCacheConventions.Tags.Products
            ],
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);
    }

    public async Task InvalidateCategoriesAsync(string reason, CancellationToken cancellationToken = default)
    {
        await cache.RemoveAsync(
            CatalogCacheConventions.Keys.Categories,
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);

        await cache.RemoveByTagsAsync(
            [
                CatalogCacheConventions.Tags.Categories,
                CatalogCacheConventions.Tags.Products,
                CatalogCacheConventions.Tags.ProductDetails
            ],
            CatalogCacheConventions.ModuleName,
            reason,
            cancellationToken);
    }
}
