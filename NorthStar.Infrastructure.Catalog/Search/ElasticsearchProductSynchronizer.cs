using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchProductSynchronizer(
    ElasticsearchClient client,
    IProductSearchSource source,
    IProductSearchIndexer indexer,
    IOptions<ElasticsearchOptions> options,
    IOptions<SemanticSearchOptions> semanticOptions,
    IProductEmbeddingQueue embeddingQueue,
    ILogger<ElasticsearchProductSynchronizer> logger) : IProductSearchSynchronizer
{
    private static volatile bool _indexEnsured;
    private readonly ElasticsearchOptions _options = options.Value;
    private readonly SemanticSearchOptions _semanticOptions = semanticOptions.Value;

    public async Task SyncProductAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return;

        if (!_indexEnsured)
        {
            await indexer.EnsureIndexAsync(cancellationToken);
            _indexEnsured = true;
        }

        var activeProduct = await source.GetActiveByIdAsync(productId, cancellationToken);
        if (activeProduct is null)
        {
            await DeleteProductAsync(productId, cancellationToken);
            return;
        }

        var doc = ProductSearchDocument.FromSource(activeProduct);
        var docId = productId.ToString("D");

        if (_semanticOptions.Enabled)
        {
            var canonicalText = ProductEmbeddingTextBuilder.BuildDocumentText(activeProduct, _semanticOptions.DocumentPrefix);
            var expectedHash = ProductEmbeddingTextBuilder.ComputeContentHash(_semanticOptions.ModelVersionKey, canonicalText);

            // Check if the existing indexed document already has an up-to-date vector for this exact semantic text.
            // If only non-semantic fields changed (price, stock, image, rating, featured), preserve the existing vector via partial update!
            var preserveExistingVector = await HasMatchingEmbeddingAsync(docId, _semanticOptions.ModelVersionKey, expectedHash, cancellationToken);
            if (preserveExistingVector)
            {
                var updated = await PartialUpdateLexicalFieldsAsync(docId, doc, cancellationToken);
                if (updated)
                {
                    logger.LogDebug(
                        "Partially synchronized lexical fields for product {ProductId} while preserving existing embedding.",
                        productId);
                    return;
                }
            }
        }

        // Standard lexical upsert (immediately searchable). If semantic search is enabled, enqueue async vector generation
        // so product create/update is NEVER blocked or failed by external embedding API latency or outages.
        var response = await client.IndexAsync(doc, idx => idx
            .Index(_options.IndexAlias)
            .Id(docId)
            .Refresh(Refresh.WaitFor),
            cancellationToken);

        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Failed to sync product {ProductId} to Elasticsearch alias {Alias}: {Debug}",
                productId,
                _options.IndexAlias,
                response.DebugInformation);
            return;
        }

        logger.LogDebug("Synchronized product {ProductId} to Elasticsearch alias {Alias}.", productId, _options.IndexAlias);

        if (_semanticOptions.Enabled)
        {
            embeddingQueue.TryEnqueue(productId);
        }
    }

    public async Task DeleteProductAsync(Guid productId, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return;

        var response = await client.DeleteAsync<ProductSearchDocument>(productId.ToString("D"), d => d
            .Index(_options.IndexAlias)
            .Refresh(Refresh.WaitFor),
            cancellationToken);

        if (!response.IsValidResponse && response.ApiCallDetails.HttpStatusCode != 404)
        {
            logger.LogWarning(
                "Failed to delete product {ProductId} from Elasticsearch alias {Alias}: {Debug}",
                productId,
                _options.IndexAlias,
                response.DebugInformation);
        }
        else
        {
            logger.LogDebug("Removed product {ProductId} from Elasticsearch alias {Alias}.", productId, _options.IndexAlias);
        }
    }

    private async Task<bool> HasMatchingEmbeddingAsync(
        string docId,
        string expectedModel,
        string expectedHash,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.Transport.RequestAsync<StringResponse>(
                Elastic.Transport.HttpMethod.GET,
                $"/{Uri.EscapeDataString(_options.IndexAlias)}/_source/{Uri.EscapeDataString(docId)}?_source_includes=embeddingModel,embeddingContentHash",
                cancellationToken: cancellationToken);

            if (!response.ApiCallDetails.HasSuccessfulStatusCode || string.IsNullOrWhiteSpace(response.Body))
                return false;

            using var json = JsonDocument.Parse(response.Body);
            var root = json.RootElement;
            var model = root.TryGetProperty("embeddingModel", out var mProp) ? mProp.GetString() : null;
            var hash = root.TryGetProperty("embeddingContentHash", out var hProp) ? hProp.GetString() : null;

            return string.Equals(model, expectedModel, StringComparison.Ordinal)
                && string.Equals(hash, expectedHash, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Could not inspect existing embedding metadata for product {ProductId}; falling back to full lexical index.", docId);
            return false;
        }
    }

    private async Task<bool> PartialUpdateLexicalFieldsAsync(
        string docId,
        ProductSearchDocument doc,
        CancellationToken cancellationToken)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new
            {
                doc = new
                {
                    id = doc.Id,
                    name = doc.Name,
                    description = doc.Description,
                    sku = doc.SKU,
                    basePrice = doc.BasePrice,
                    discountPrice = doc.DiscountPrice,
                    effectivePrice = doc.EffectivePrice,
                    isActive = doc.IsActive,
                    isFeatured = doc.IsFeatured,
                    averageRating = doc.AverageRating,
                    version = doc.Version,
                    brandId = doc.BrandId,
                    brandName = doc.BrandName,
                    categoryId = doc.CategoryId,
                    categoryName = doc.CategoryName,
                    parentCategoryName = doc.ParentCategoryName,
                    createdAt = doc.CreatedAt,
                    deletedAt = doc.DeletedAt,
                    mainImageUrl = doc.MainImageUrl,
                    isInStock = doc.IsInStock,
                    sizes = doc.Sizes,
                    colors = doc.Colors
                },
                doc_as_upsert = true
            });

            var response = await client.Transport.RequestAsync<StringResponse>(
                Elastic.Transport.HttpMethod.POST,
                $"/{Uri.EscapeDataString(_options.IndexAlias)}/_update/{Uri.EscapeDataString(docId)}?refresh=wait_for",
                PostData.String(payload),
                cancellationToken: cancellationToken);

            return response.ApiCallDetails.HasSuccessfulStatusCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogDebug(ex, "Partial lexical update failed for product {ProductId}; falling back to full document index.", docId);
            return false;
        }
    }
}
