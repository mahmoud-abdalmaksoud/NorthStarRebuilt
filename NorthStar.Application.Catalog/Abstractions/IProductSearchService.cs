using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Application.Catalog.Abstractions;

public sealed record ProductSuggestionDto(
    Guid Id,
    string Name,
    string SKU,
    decimal BasePrice,
    decimal? DiscountPrice,
    string? BrandName,
    string? CategoryName,
    string? MainImageUrl);

public sealed record ProductIndexDocument(
    Guid Id,
    string Name,
    string Description,
    string SKU,
    decimal BasePrice,
    decimal? DiscountPrice,
    bool IsActive,
    bool IsFeatured,
    decimal AverageRating,
    string Version,
    Guid? BrandId,
    string? BrandName,
    Guid? CategoryId,
    string? CategoryName,
    DateTime CreatedAt,
    DateTime? DeletedAt,
    string? MainImageUrl,
    bool IsInStock,
    IReadOnlyList<string> Sizes,
    IReadOnlyList<string> Colors,
    string? ParentCategoryName = null);

public sealed record ProductReindexResult(
    string IndexName,
    string AliasName,
    int IndexedCount,
    int FailedCount,
    long ElapsedMilliseconds,
    int EmbeddedCount = 0,
    int EmbeddingFailedCount = 0);

public interface IProductSearchService
{
    bool IsEnabled { get; }

    Task<PagedResult<ProductSummaryDto>?> SearchAsync(
        ProductSearch search,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ProductSuggestionDto>?> AutocompleteAsync(
        string query,
        int limit,
        CancellationToken cancellationToken = default);
}

public interface IProductSearchSynchronizer
{
    Task SyncProductAsync(Guid productId, CancellationToken cancellationToken = default);
    Task DeleteProductAsync(Guid productId, CancellationToken cancellationToken = default);
}

public sealed class NullProductSearchSynchronizer : IProductSearchSynchronizer
{
    public static NullProductSearchSynchronizer Instance { get; } = new();

    private NullProductSearchSynchronizer()
    {
    }

    public Task SyncProductAsync(Guid productId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task DeleteProductAsync(Guid productId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}

public interface IProductSearchIndexer
{
    Task EnsureIndexAsync(CancellationToken cancellationToken = default);
    Task<ProductReindexResult> ReindexAllAsync(CancellationToken cancellationToken = default);
}

public interface IProductSearchSource
{
    Task<IReadOnlyList<ProductIndexDocument>> GetAllActiveAsync(CancellationToken cancellationToken = default);
    IAsyncEnumerable<IReadOnlyList<ProductIndexDocument>> StreamActiveBatchesAsync(int batchSize, CancellationToken cancellationToken = default);
    Task<ProductIndexDocument?> GetActiveByIdAsync(Guid productId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetActiveIdsByCategoryAsync(Guid categoryId, CancellationToken cancellationToken = default);
}
