using System.Diagnostics;
using System.Text.Json;
using Elastic.Clients.Elasticsearch;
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
    ILogger<ElasticsearchProductIndexer> logger) : IProductSearchIndexer
{
    private readonly ElasticsearchOptions _options = options.Value;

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
            "Created Elasticsearch index {IndexName} with write alias {AliasName}.",
            initialIndexName,
            _options.IndexAlias);
    }

    public async Task<ProductReindexResult> ReindexAllAsync(CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled)
            throw new InvalidOperationException("Elasticsearch is disabled in configuration.");

        var stopwatch = Stopwatch.StartNew();
        var products = await source.GetAllActiveAsync(cancellationToken);

        var existingIndices = await GetIndicesForAliasAsync(cancellationToken);
        var nextIndexName = ResolveTargetIndexName(existingIndices);

        var indexExists = await client.Indices.ExistsAsync(nextIndexName, cancellationToken);
        if (!indexExists.Exists)
        {
            await CreateConfiguredIndexAsync(nextIndexName, cancellationToken);
        }

        var indexedCount = 0;
        var failedCount = 0;

        if (products.Count > 0)
        {
            var docs = products.Select(ProductSearchDocument.FromSource).ToArray();
            const int batchSize = 200;

            for (var offset = 0; offset < docs.Length; offset += batchSize)
            {
                var batch = docs.Skip(offset).Take(batchSize).ToArray();
                var bulkResponse = await client.BulkAsync(b => b
                    .Index(nextIndexName)
                    .Refresh(Refresh.False)
                    .IndexMany(batch, (descriptor, doc) => descriptor.Id(doc.Id.ToString("D"))),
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
                    indexedCount += batch.Length - bulkResponse.ItemsWithErrors.Count();
                }
                else if (!bulkResponse.IsValidResponse)
                {
                    throw new InvalidOperationException(
                        $"Elasticsearch bulk indexing failed for '{nextIndexName}': {bulkResponse.DebugInformation}");
                }
                else
                {
                    indexedCount += batch.Length;
                }
            }

            await client.Indices.RefreshAsync(nextIndexName, cancellationToken);
        }
        else
        {
            await client.Indices.RefreshAsync(nextIndexName, cancellationToken);
        }

        // Atomically point alias to the freshly indexed target index and detach old indices.
        var actionsList = new List<object>();
        foreach (var oldIndex in existingIndices.Where(idx => !string.Equals(idx, nextIndexName, StringComparison.OrdinalIgnoreCase)))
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

        // Remove superseded versioned indices cleanly after the alias swap.
        foreach (var oldIndex in existingIndices.Where(idx => !string.Equals(idx, nextIndexName, StringComparison.OrdinalIgnoreCase)))
        {
            var deleteOld = await client.Indices.DeleteAsync(oldIndex, cancellationToken);
            if (!deleteOld.IsValidResponse)
            {
                logger.LogWarning("Could not delete superseded index {OldIndex}: {Debug}", oldIndex, deleteOld.DebugInformation);
            }
        }

        stopwatch.Stop();
        logger.LogInformation(
            "Reindexed {IndexedCount} active products into {IndexName} (alias {AliasName}) in {ElapsedMs}ms (failed={FailedCount}).",
            indexedCount,
            nextIndexName,
            _options.IndexAlias,
            stopwatch.ElapsedMilliseconds,
            failedCount);

        return new ProductReindexResult(
            nextIndexName,
            _options.IndexAlias,
            indexedCount,
            failedCount,
            stopwatch.ElapsedMilliseconds);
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

        var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
        return $"{_options.IndexPrefix}{timestamp}";
    }

    private async Task CreateConfiguredIndexAsync(string indexName, CancellationToken cancellationToken)
    {
        var definition = new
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
                    ["createdAt"] = new { type = "date" },
                    ["deletedAt"] = new { type = "date" },
                    ["mainImageUrl"] = new { type = "keyword", index = false },
                    ["isInStock"] = new { type = "boolean" },
                    ["sizes"] = new { type = "keyword", normalizer = "lowercase_normalizer" },
                    ["colors"] = new { type = "keyword", normalizer = "lowercase_normalizer" }
                }
            }
        };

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
}
