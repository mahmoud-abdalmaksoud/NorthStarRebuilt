using System.Diagnostics;
using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Elastic.Transport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchProductIndexer(
    ElasticsearchClient client,
    IProductSearchSource source,
    IOptions<ElasticsearchOptions> options,
    IOptions<SemanticSearchOptions> semanticOptions,
    IEmbeddingProvider embeddingProvider,
    ILogger<ElasticsearchProductIndexer> logger) : IProductSearchIndexer
{
    private readonly ElasticsearchOptions _options = options.Value;
    private readonly SemanticSearchOptions _semanticOptions = semanticOptions.Value;

    public async Task EnsureIndexAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            return;

        var aliasExists = await client.Indices.ExistsAliasAsync(
            new ExistsAliasRequest(Names.Parse(_options.IndexAlias)),
            cancellationToken);

        if (aliasExists.Exists)
            return;

        var initialIndexName = $"{_options.IndexPrefix}1";
        await CreateConfiguredIndexAsync(initialIndexName, cancellationToken);

        var aliasPayload = JsonSerializer.Serialize(new
        {
            actions = new object[]
            {
                new { add = new { index = initialIndexName, alias = _options.IndexAlias, is_write_index = true } }
            }
        });

        var aliasResponse = await client.Transport.RequestAsync<StringResponse>(
            Elastic.Transport.HttpMethod.POST,
            "/_aliases",
            PostData.String(aliasPayload),
            cancellationToken: cancellationToken);

        if (!aliasResponse.ApiCallDetails.HasSuccessfulStatusCode)
        {
            throw new InvalidOperationException(
                $"Failed to attach alias '{_options.IndexAlias}' to index '{initialIndexName}': {aliasResponse.Body}");
        }

        logger.LogInformation(
            "Created Elasticsearch index {IndexName} with write alias {AliasName} (denseVectorDims={Dims}, indexType={IndexType}).",
            initialIndexName,
            _options.IndexAlias,
            _semanticOptions.Dimensions,
            _semanticOptions.VectorIndexType);
    }

    public async Task<ProductReindexResult> ReindexAllAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            throw new InvalidOperationException("Elasticsearch is disabled in configuration.");

        var stopwatch = Stopwatch.StartNew();

        var existingIndices = await GetIndicesForAliasAsync(cancellationToken);
        var nextIndexName = ResolveTargetIndexName(existingIndices);

        var indexExists = await client.Indices.ExistsAsync(nextIndexName, cancellationToken);
        if (!indexExists.Exists)
        {
            await CreateConfiguredIndexAsync(nextIndexName, cancellationToken);
        }

        var indexedCount = 0;
        var failedCount = 0;
        var embeddedCount = 0;
        var embeddingFailedCount = 0;

        var shouldEmbed = _semanticOptions.Enabled && embeddingProvider.IsEnabled;
        var modelVersionKey = _semanticOptions.ModelVersionKey;
        var streamBatchSize = shouldEmbed
            ? Math.Clamp(_semanticOptions.BatchSize, 1, GoogleGeminiEmbeddingProvider.MaxGoogleBatchSize)
            : 200;
        var batchIndex = 0;

        // Stream active products from SQL Server in bounded keyset-paginated batches so large catalogs
        // never load entirely into application memory.
        await foreach (var productsBatch in source.StreamActiveBatchesAsync(streamBatchSize, cancellationToken))
        {
            if (productsBatch.Count == 0)
                continue;

            var reusableVectors = shouldEmbed && existingIndices.Count > 0
                ? await LoadReusableVectorsAsync(productsBatch.Select(p => p.Id).ToArray(), cancellationToken)
                : new Dictionary<Guid, ReusableVector>();

            var docs = new ProductSearchDocument[productsBatch.Count];
            var pendingEmbeddingIndices = new List<int>();
            var pendingEmbeddingTexts = new List<string>();
            var pendingEmbeddingHashes = new List<string>();

            for (var i = 0; i < productsBatch.Count; i++)
            {
                var product = productsBatch[i];
                var doc = ProductSearchDocument.FromSource(product);

                if (shouldEmbed)
                {
                    var canonicalText = ProductEmbeddingTextBuilder.BuildDocumentText(product, _semanticOptions.DocumentPrefix);
                    var contentHash = ProductEmbeddingTextBuilder.ComputeContentHash(modelVersionKey, canonicalText);

                    if (reusableVectors.TryGetValue(product.Id, out var existing)
                        && string.Equals(existing.Model, modelVersionKey, StringComparison.Ordinal)
                        && string.Equals(existing.ContentHash, contentHash, StringComparison.Ordinal)
                        && existing.Vector is { Length: > 0 }
                        && existing.Vector.Length == _semanticOptions.Dimensions)
                    {
                        doc.Embedding = existing.Vector;
                        doc.EmbeddingModel = existing.Model;
                        doc.EmbeddingContentHash = existing.ContentHash;
                        doc.EmbeddedAt = existing.EmbeddedAt ?? DateTime.UtcNow;
                        embeddedCount++;
                    }
                    else if (canonicalText.Length > 0)
                    {
                        pendingEmbeddingIndices.Add(i);
                        pendingEmbeddingTexts.Add(canonicalText);
                        pendingEmbeddingHashes.Add(contentHash);
                    }
                }

                docs[i] = doc;
            }

            // Generate embeddings for this batch with controlled pacing; never abort lexical indexing on transient embedding failure.
            if (shouldEmbed && pendingEmbeddingIndices.Count > 0)
            {
                if (batchIndex > 0 && _semanticOptions.BatchDelayMilliseconds > 0)
                {
                    await Task.Delay(_semanticOptions.BatchDelayMilliseconds, cancellationToken);
                }

                var vectors = await embeddingProvider.GenerateBatchEmbeddingsAsync(
                    pendingEmbeddingTexts,
                    EmbeddingInputKind.Document,
                    cancellationToken);

                var nowUtc = DateTime.UtcNow;
                for (var j = 0; j < pendingEmbeddingIndices.Count; j++)
                {
                    var docIdx = pendingEmbeddingIndices[j];
                    var vector = j < vectors.Count ? vectors[j] : null;
                    if (vector is { Length: > 0 })
                    {
                        docs[docIdx].Embedding = vector;
                        docs[docIdx].EmbeddingModel = modelVersionKey;
                        docs[docIdx].EmbeddingContentHash = pendingEmbeddingHashes[j];
                        docs[docIdx].EmbeddedAt = nowUtc;
                        embeddedCount++;
                    }
                    else
                    {
                        embeddingFailedCount++;
                    }
                }
            }

            var bulkResponse = await client.BulkAsync(b => b
                .Index(nextIndexName)
                .Refresh(Refresh.False)
                .IndexMany(docs, (descriptor, doc) => descriptor.Id(doc.Id.ToString("D"))),
                cancellationToken);

            if (bulkResponse.Errors)
            {
                foreach (var item in bulkResponse.ItemsWithErrors)
                {
                    failedCount++;
                    logger.LogWarning(
                        "Failed to index product {ProductId} into {IndexName}: {Reason}",
                        item.Id,
                        nextIndexName,
                        item.Error?.Reason);
                }
                indexedCount += docs.Length - bulkResponse.ItemsWithErrors.Count();
            }
            else if (!bulkResponse.IsValidResponse)
            {
                throw new InvalidOperationException(
                    $"Elasticsearch bulk indexing failed for '{nextIndexName}': {bulkResponse.DebugInformation}");
            }
            else
            {
                indexedCount += docs.Length;
            }

            batchIndex++;
        }

        await client.Indices.RefreshAsync(nextIndexName, cancellationToken);

        // Atomically point alias to the freshly indexed target index and detach old indices.
        var actionsList = new List<object>();
        var superseded = existingIndices
            .Where(idx => !string.Equals(idx, nextIndexName, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(idx => idx, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var oldIndex in superseded)
        {
            actionsList.Add(new { remove = new { index = oldIndex, alias = _options.IndexAlias } });
        }
        actionsList.Add(new { add = new { index = nextIndexName, alias = _options.IndexAlias, is_write_index = true } });

        var aliasPayload = JsonSerializer.Serialize(new { actions = actionsList });
        var swapResponse = await client.Transport.RequestAsync<StringResponse>(
            Elastic.Transport.HttpMethod.POST,
            "/_aliases",
            PostData.String(aliasPayload),
            cancellationToken: cancellationToken);

        if (!swapResponse.ApiCallDetails.HasSuccessfulStatusCode)
        {
            throw new InvalidOperationException(
                $"Failed to update alias '{_options.IndexAlias}' to '{nextIndexName}': {swapResponse.Body}");
        }

        // Optionally retain the immediately previous index detached for instant rollback; clean up older ones.
        var indicesToDelete = _options.RetainPreviousIndexOnReindex
            ? superseded.Skip(1)
            : superseded;

        foreach (var oldIndex in indicesToDelete)
        {
            var deleteOld = await client.Indices.DeleteAsync(oldIndex, cancellationToken);
            if (!deleteOld.IsValidResponse)
            {
                logger.LogWarning("Could not delete superseded index {OldIndex}: {Debug}", oldIndex, deleteOld.DebugInformation);
            }
        }

        if (_options.RetainPreviousIndexOnReindex && superseded.Length > 0)
        {
            logger.LogInformation(
                "Retained previous index {PreviousIndex} detached for rollback safety.",
                superseded[0]);
        }

        stopwatch.Stop();
        logger.LogInformation(
            "Reindexed {IndexedCount} active products into {IndexName} (alias {AliasName}) in {ElapsedMs}ms (failed={FailedCount}, embedded={EmbeddedCount}, embeddingFailed={EmbeddingFailedCount}).",
            indexedCount,
            nextIndexName,
            _options.IndexAlias,
            stopwatch.ElapsedMilliseconds,
            failedCount,
            embeddedCount,
            embeddingFailedCount);

        return new ProductReindexResult(
            nextIndexName,
            _options.IndexAlias,
            indexedCount,
            failedCount,
            stopwatch.ElapsedMilliseconds,
            embeddedCount,
            embeddingFailedCount);
    }

    internal object BuildIndexDefinition()
    {
        return new
        {
            settings = new
            {
                number_of_shards = _options.NumberOfShards,
                number_of_replicas = _options.NumberOfReplicas,
                refresh_interval = "1s",
                analysis = new
                {
                    normalizer = new
                    {
                        lowercase_normalizer = new
                        {
                            type = "custom",
                            filter = new[] { "lowercase", "asciifolding" }
                        }
                    },
                    filter = new
                    {
                        autocomplete_edge_ngram = new
                        {
                            type = "edge_ngram",
                            min_gram = 2,
                            max_gram = 20
                        }
                    },
                    analyzer = new
                    {
                        product_text_analyzer = new
                        {
                            type = "custom",
                            tokenizer = "standard",
                            filter = new[] { "lowercase", "asciifolding" }
                        },
                        autocomplete_index_analyzer = new
                        {
                            type = "custom",
                            tokenizer = "standard",
                            filter = new[] { "lowercase", "asciifolding", "autocomplete_edge_ngram" }
                        },
                        autocomplete_search_analyzer = new
                        {
                            type = "custom",
                            tokenizer = "standard",
                            filter = new[] { "lowercase", "asciifolding" }
                        }
                    }
                }
            },
            mappings = new
            {
                dynamic = "strict",
                properties = new Dictionary<string, object>
                {
                    ["id"] = new { type = "keyword" },
                    ["name"] = new
                    {
                        type = "text",
                        analyzer = "product_text_analyzer",
                        fields = new
                        {
                            keyword = new { type = "keyword", normalizer = "lowercase_normalizer" },
                            autocomplete = new
                            {
                                type = "text",
                                analyzer = "autocomplete_index_analyzer",
                                search_analyzer = "autocomplete_search_analyzer"
                            }
                        }
                    },
                    ["description"] = new { type = "text", analyzer = "product_text_analyzer" },
                    ["sku"] = new
                    {
                        type = "keyword",
                        normalizer = "lowercase_normalizer",
                        fields = new
                        {
                            text = new { type = "text", analyzer = "product_text_analyzer" },
                            autocomplete = new
                            {
                                type = "text",
                                analyzer = "autocomplete_index_analyzer",
                                search_analyzer = "autocomplete_search_analyzer"
                            }
                        }
                    },
                    ["basePrice"] = new { type = "double" },
                    ["discountPrice"] = new { type = "double" },
                    ["effectivePrice"] = new { type = "double" },
                    ["isActive"] = new { type = "boolean" },
                    ["isFeatured"] = new { type = "boolean" },
                    ["averageRating"] = new { type = "double" },
                    ["version"] = new { type = "keyword", index = false },
                    ["brandId"] = new { type = "keyword" },
                    ["brandName"] = new
                    {
                        type = "text",
                        analyzer = "product_text_analyzer",
                        fields = new
                        {
                            keyword = new { type = "keyword", normalizer = "lowercase_normalizer" },
                            autocomplete = new
                            {
                                type = "text",
                                analyzer = "autocomplete_index_analyzer",
                                search_analyzer = "autocomplete_search_analyzer"
                            }
                        }
                    },
                    ["categoryId"] = new { type = "keyword" },
                    ["categoryName"] = new
                    {
                        type = "text",
                        analyzer = "product_text_analyzer",
                        fields = new
                        {
                            keyword = new { type = "keyword", normalizer = "lowercase_normalizer" },
                            autocomplete = new
                            {
                                type = "text",
                                analyzer = "autocomplete_index_analyzer",
                                search_analyzer = "autocomplete_search_analyzer"
                            }
                        }
                    },
                    ["parentCategoryName"] = new
                    {
                        type = "text",
                        analyzer = "product_text_analyzer",
                        fields = new
                        {
                            keyword = new { type = "keyword", normalizer = "lowercase_normalizer" }
                        }
                    },
                    ["createdAt"] = new { type = "date" },
                    ["deletedAt"] = new { type = "date" },
                    ["mainImageUrl"] = new { type = "keyword", index = false },
                    ["isInStock"] = new { type = "boolean" },
                    ["sizes"] = new { type = "keyword", normalizer = "lowercase_normalizer" },
                    ["colors"] = new { type = "keyword", normalizer = "lowercase_normalizer" },
                    ["embedding"] = new
                    {
                        type = "dense_vector",
                        dims = _semanticOptions.Dimensions,
                        index = true,
                        similarity = _semanticOptions.Similarity,
                        index_options = new
                        {
                            type = _semanticOptions.VectorIndexType,
                            m = _semanticOptions.HnswM,
                            ef_construction = _semanticOptions.HnswEfConstruction
                        }
                    },
                    ["embeddingModel"] = new { type = "keyword" },
                    ["embeddingContentHash"] = new { type = "keyword", index = false },
                    ["embeddedAt"] = new { type = "date" }
                }
            }
        };
    }

    private async Task<Dictionary<Guid, ReusableVector>> LoadReusableVectorsAsync(
        IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<Guid, ReusableVector>();
        if (productIds.Count == 0)
            return result;

        try
        {
            const int batchSize = 100;
            Field[] fields = [new("id"), new("embedding"), new("embeddingModel"), new("embeddingContentHash"), new("embeddedAt")];

            for (var offset = 0; offset < productIds.Count; offset += batchSize)
            {
                var idsBatch = productIds.Skip(offset).Take(batchSize).Select(id => (FieldValue)id.ToString("D")).ToArray();
                var response = await client.SearchAsync<ProductSearchDocument>(s => s
                    .Index(_options.IndexAlias)
                    .Size(idsBatch.Length)
                    .Source(new SourceConfig(new Elastic.Clients.Elasticsearch.Core.Search.SourceFilter { Includes = Fields.FromFields(fields) }))
                    .Query(q => q.Terms(t => t.Field(new Field("id")).Terms(new Elastic.Clients.Elasticsearch.QueryDsl.TermsQueryField(idsBatch)))),
                    cancellationToken);

                if (!response.IsValidResponse)
                    break;

                foreach (var doc in response.Documents)
                {
                    if (doc.Embedding is { Length: > 0 } && !string.IsNullOrEmpty(doc.EmbeddingModel) && !string.IsNullOrEmpty(doc.EmbeddingContentHash))
                    {
                        result[doc.Id] = new ReusableVector(doc.Embedding, doc.EmbeddingModel, doc.EmbeddingContentHash, doc.EmbeddedAt);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not load reusable embeddings from previous alias {Alias}; will regenerate.", _options.IndexAlias);
        }

        return result;
    }

    private async Task<IReadOnlyList<string>> GetIndicesForAliasAsync(CancellationToken cancellationToken)
    {
        var response = await client.Indices.GetAliasAsync(
            new GetAliasRequest(Names.Parse(_options.IndexAlias)),
            cancellationToken);

        if (!response.IsValidResponse || response.Aliases is null)
            return [];

        return response.Aliases.Keys.Select(k => k.ToString()).ToArray();
    }

    private string ResolveTargetIndexName(IReadOnlyList<string> existingIndices)
    {
        var defaultIndex = $"{_options.IndexPrefix}1";
        if (existingIndices.Count == 0)
            return defaultIndex;

        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
        return $"{_options.IndexPrefix}{timestamp}";
    }

    private async Task CreateConfiguredIndexAsync(string indexName, CancellationToken cancellationToken)
    {
        var definition = BuildIndexDefinition();
        var json = JsonSerializer.Serialize(definition);
        var response = await client.Transport.RequestAsync<StringResponse>(
            Elastic.Transport.HttpMethod.PUT,
            $"/{Uri.EscapeDataString(indexName)}",
            PostData.String(json),
            cancellationToken: cancellationToken);

        if (!response.ApiCallDetails.HasSuccessfulStatusCode)
        {
            throw new InvalidOperationException(
                $"Failed to create Elasticsearch index '{indexName}': {response.Body}");
        }
    }

    private sealed record ReusableVector(float[] Vector, string Model, string ContentHash, DateTime? EmbeddedAt);
}
