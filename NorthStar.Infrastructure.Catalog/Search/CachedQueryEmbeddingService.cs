using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Infrastructure.Catalog.Search;

/// <summary>
/// Resolves query embeddings with HybridCache (L1 memory + L2 Redis) caching keyed by
/// (modelVersionKey, normalizedQuery), eliminating redundant API calls and lowering query latency to sub-millisecond on hits.
/// Failed or unavailable embedding generations are never cached.
/// </summary>
internal sealed class CachedQueryEmbeddingService(
    IEmbeddingProvider embeddingProvider,
    IOptions<SemanticSearchOptions> options,
    IApplicationCache? cache = null,
    ILogger<CachedQueryEmbeddingService>? logger = null)
{
    private readonly SemanticSearchOptions _options = options.Value;
    private readonly IApplicationCache _cache = cache ?? NullApplicationCache.Instance;
    private readonly ILogger<CachedQueryEmbeddingService> _logger = logger ?? NullLogger<CachedQueryEmbeddingService>.Instance;

    public bool IsEnabled => _options.Enabled && embeddingProvider.IsEnabled;

    public string ModelVersionKey => embeddingProvider.ModelVersionKey;

    public async Task<float[]?> GetQueryEmbeddingAsync(
        string semanticQueryText,
        CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(semanticQueryText))
            return null;

        var preparedText = ProductEmbeddingTextBuilder.BuildQueryText(semanticQueryText, _options.QueryPrefix);
        if (preparedText.Length == 0)
            return null;

        if (!_options.EnableQueryEmbeddingCache)
        {
            return await embeddingProvider.GenerateEmbeddingAsync(preparedText, EmbeddingInputKind.Query, cancellationToken);
        }

        var cacheKey = CatalogCacheConventions.Keys.QueryEmbedding(embeddingProvider.ModelVersionKey, preparedText);
        var context = new CacheExecutionContext(
            Module: CatalogCacheConventions.ModuleName,
            Operation: "QueryEmbedding",
            PolicyName: CatalogCacheConventions.Policies.QueryEmbedding,
            Key: cacheKey,
            Tags: [],
            BypassCache: false);

        try
        {
            var result = await _cache.GetOrCreateResultAsync(
                context,
                async ct =>
                {
                    var vector = await embeddingProvider.GenerateEmbeddingAsync(preparedText, EmbeddingInputKind.Query, ct);
                    return vector is { Length: > 0 }
                        ? Result<float[]>.Success(vector)
                        : Result<float[]>.Failure(new Error("catalog.embedding.unavailable", "Query embedding generation returned no vector.", ErrorKind.Unavailable));
                },
                cancellationToken);

            return result.IsSuccess ? result.Value : null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Query embedding cache lookup failed; attempting direct provider fallback.");
            return await embeddingProvider.GenerateEmbeddingAsync(preparedText, EmbeddingInputKind.Query, cancellationToken);
        }
    }
}
