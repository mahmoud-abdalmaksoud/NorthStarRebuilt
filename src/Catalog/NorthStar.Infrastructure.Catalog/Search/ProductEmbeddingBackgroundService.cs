using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.Core.Search;
using Elastic.Clients.Elasticsearch.QueryDsl;
using Elastic.Transport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal interface IProductEmbeddingQueue
{
    void TryEnqueue(Guid productId);
}

internal sealed class ProductEmbeddingQueue : IProductEmbeddingQueue
{
    private readonly Channel<Guid> _channel = Channel.CreateBounded<Guid>(new BoundedChannelOptions(4096)
    {
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = false
    });

    private readonly ConcurrentDictionary<Guid, byte> _pending = new();

    public ChannelReader<Guid> Reader => _channel.Reader;

    public void TryEnqueue(Guid productId)
    {
        if (productId == Guid.Empty)
            return;

        if (_pending.TryAdd(productId, 0))
        {
            if (!_channel.Writer.TryWrite(productId))
            {
                _pending.TryRemove(productId, out _);
            }
        }
    }

    public void MarkDequeued(Guid productId) => _pending.TryRemove(productId, out _);
}

internal sealed class NullProductEmbeddingQueue : IProductEmbeddingQueue
{
    public static NullProductEmbeddingQueue Instance { get; } = new();

    public void TryEnqueue(Guid productId)
    {
    }
}

internal sealed class ProductEmbeddingDiagnostics
{
    private long _succeededCount;
    private long _failedCount;
    private readonly ConcurrentDictionary<Guid, string> _failedProducts = new();

    public long SucceededCount => Interlocked.Read(ref _succeededCount);
    public long FailedCount => Interlocked.Read(ref _failedCount);
    public int CurrentlyFailedProductCount => _failedProducts.Count;

    public void RecordSuccess(Guid productId)
    {
        Interlocked.Increment(ref _succeededCount);
        _failedProducts.TryRemove(productId, out _);
    }

    public void RecordFailure(Guid productId, string reason)
    {
        Interlocked.Increment(ref _failedCount);
        if (_failedProducts.Count < 1000)
            _failedProducts[productId] = reason;
    }

    public IReadOnlyCollection<Guid> GetFailedProductIds() => _failedProducts.Keys.ToArray();
}

/// <summary>
/// Generates and partially updates Elasticsearch dense_vector embeddings for batches of products
/// from authoritative SQL Server records without overwriting concurrent lexical/operational fields.
/// </summary>
internal sealed class ProductEmbeddingBackfillProcessor(
    ElasticsearchClient client,
    IProductSearchSource source,
    IEmbeddingProvider embeddingProvider,
    IOptions<ElasticsearchOptions> esOptions,
    IOptions<SemanticSearchOptions> semanticOptions,
    ILogger<ProductEmbeddingBackfillProcessor> logger,
    ProductEmbeddingDiagnostics? diagnostics = null)
{
    private readonly ElasticsearchOptions _esOptions = esOptions.Value;
    private readonly SemanticSearchOptions _semanticOptions = semanticOptions.Value;

    public async Task<int> ProcessProductIdsAsync(
        IReadOnlyList<Guid> productIds,
        CancellationToken cancellationToken)
    {
        if (!_esOptions.Enabled || !_semanticOptions.Enabled || !embeddingProvider.IsEnabled || productIds.Count == 0)
            return 0;

        var uniqueIds = productIds.Distinct().ToArray();
        var activeProducts = new List<ProductIndexDocument>(uniqueIds.Length);
        foreach (var id in uniqueIds)
        {
            var product = await source.GetActiveByIdAsync(id, cancellationToken);
            if (product is not null)
                activeProducts.Add(product);
        }

        if (activeProducts.Count == 0)
            return 0;

        var modelVersionKey = _semanticOptions.ModelVersionKey;
        var items = activeProducts
            .Select(p =>
            {
                var text = ProductEmbeddingTextBuilder.BuildDocumentText(p, _semanticOptions.DocumentPrefix);
                var hash = ProductEmbeddingTextBuilder.ComputeContentHash(modelVersionKey, text);
                return (Product: p, Text: text, Hash: hash);
            })
            .Where(x => x.Text.Length > 0)
            .ToArray();

        if (items.Length == 0)
            return 0;

        var vectors = await embeddingProvider.GenerateBatchEmbeddingsAsync(
            items.Select(x => x.Text).ToArray(),
            EmbeddingInputKind.Document,
            cancellationToken);

        var updatedCount = 0;
        var nowUtc = DateTime.UtcNow;
        var ndjsonLines = new List<string>(items.Length * 2);

        for (var i = 0; i < items.Length; i++)
        {
            var vector = i < vectors.Count ? vectors[i] : null;
            var item = items[i];
            if (vector is null)
            {
                diagnostics?.RecordFailure(item.Product.Id, "Embedding provider returned null vector.");
                continue;
            }
            var actionLine = JsonSerializer.Serialize(new
            {
                update = new
                {
                    _index = _esOptions.IndexAlias,
                    _id = item.Product.Id.ToString("D")
                }
            });

            var docLine = JsonSerializer.Serialize(new
            {
                doc = new
                {
                    embedding = vector,
                    embeddingModel = modelVersionKey,
                    embeddingContentHash = item.Hash,
                    embeddedAt = nowUtc
                }
            });

            ndjsonLines.Add(actionLine);
            ndjsonLines.Add(docLine);
            updatedCount++;
            diagnostics?.RecordSuccess(item.Product.Id);
        }

        if (ndjsonLines.Count == 0)
            return 0;

        var payload = string.Join('\n', ndjsonLines) + "\n";
        var response = await client.Transport.RequestAsync<StringResponse>(
            Elastic.Transport.HttpMethod.POST,
            "/_bulk?refresh=false",
            PostData.String(payload),
            cancellationToken: cancellationToken);

        if (!response.ApiCallDetails.HasSuccessfulStatusCode)
        {
            logger.LogWarning(
                "Bulk embedding partial update failed (HTTP {Status}): {Body}",
                response.ApiCallDetails.HttpStatusCode,
                response.Body);
            return 0;
        }

        logger.LogDebug(
            "Updated embeddings for {Count} products in alias {Alias} (model={Model}).",
            updatedCount,
            _esOptions.IndexAlias,
            modelVersionKey);

        return updatedCount;
    }

    /// <summary>
    /// Self-healing sweep: discovers active Elasticsearch documents missing an embedding or stamped
    /// with an outdated embeddingModel and backfills them from SQL Server.
    /// </summary>
    public async Task<int> BackfillMissingOrStaleAsync(CancellationToken cancellationToken)
    {
        if (!_esOptions.Enabled || !_semanticOptions.Enabled || !embeddingProvider.IsEnabled)
            return 0;

        var modelVersionKey = _semanticOptions.ModelVersionKey;
        var batchSize = Math.Clamp(_semanticOptions.BackfillBatchSize, 1, 256);

        var response = await client.SearchAsync<ProductSearchDocument>(s => s
            .Index(_esOptions.IndexAlias)
            .Size(batchSize)
            .Source(new SourceConfig(new SourceFilter { Includes = Fields.FromFields([new Field("id")]) }))
            .Query(new BoolQuery
            {
                Filter = [new TermQuery(new Field("isActive")) { Value = true }],
                Should =
                [
                    new BoolQuery
                    {
                        MustNot = [new ExistsQuery { Field = new Field("embedding") }]
                    },
                    new BoolQuery
                    {
                        MustNot = [new TermQuery(new Field("embeddingModel")) { Value = modelVersionKey }]
                    }
                ],
                MinimumShouldMatch = new MinimumShouldMatch(1)
            }),
            cancellationToken);

        if (!response.IsValidResponse || response.Documents.Count == 0)
            return 0;

        var ids = response.Documents.Select(d => d.Id).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (ids.Length == 0)
            return 0;

        logger.LogInformation(
            "Found {Count} active products missing/outdated embeddings for model {Model}; running backfill batch.",
            ids.Length,
            modelVersionKey);

        return await ProcessProductIdsAsync(ids, cancellationToken);
    }
}

/// <summary>
/// Asynchronous background worker that consumes enqueued product embedding jobs in micro-batches
/// and periodically sweeps Elasticsearch for missing or stale embeddings (crash & outage self-healing).
/// </summary>
internal sealed class ProductEmbeddingBackgroundService(
    ProductEmbeddingQueue queue,
    IServiceScopeFactory scopeFactory,
    IOptions<ElasticsearchOptions> esOptions,
    IOptions<SemanticSearchOptions> semanticOptions,
    ILogger<ProductEmbeddingBackgroundService> logger) : BackgroundService
{
    private readonly ElasticsearchOptions _esOptions = esOptions.Value;
    private readonly SemanticSearchOptions _semanticOptions = semanticOptions.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_esOptions.Enabled || !_semanticOptions.Enabled || !_semanticOptions.EnableBackgroundEmbeddingWorker)
            return;

        logger.LogInformation(
            "Product embedding background worker started (model={Model}, batchSize={BatchSize}, sweepInterval={Interval}s).",
            _semanticOptions.ModelVersionKey,
            _semanticOptions.BatchSize,
            _semanticOptions.BackfillPollIntervalSeconds);

        var queueTask = DrainQueueLoopAsync(stoppingToken);
        var sweepTask = PeriodicSweepLoopAsync(stoppingToken);

        await Task.WhenAll(queueTask, sweepTask);
    }

    private async Task DrainQueueLoopAsync(CancellationToken stoppingToken)
    {
        var maxBatch = Math.Clamp(_semanticOptions.BatchSize, 1, 256);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await queue.Reader.WaitToReadAsync(stoppingToken))
                    break;

                var batch = new List<Guid>(maxBatch);
                while (batch.Count < maxBatch && queue.Reader.TryRead(out var id))
                {
                    queue.MarkDequeued(id);
                    batch.Add(id);
                }

                // Short micro-batch coalesce window to group concurrent admin mutations into one API call.
                if (batch.Count < maxBatch)
                {
                    await Task.Delay(200, stoppingToken);
                    while (batch.Count < maxBatch && queue.Reader.TryRead(out var id))
                    {
                        queue.MarkDequeued(id);
                        batch.Add(id);
                    }
                }

                if (batch.Count > 0)
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<ProductEmbeddingBackfillProcessor>();
                    await processor.ProcessProductIdsAsync(batch, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Product embedding queue batch failed; pending vectors will be retried by periodic sweep.");
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    private async Task PeriodicSweepLoopAsync(CancellationToken stoppingToken)
    {
        // Initial delay allows startup index initialization to finish first.
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(_semanticOptions.BackfillPollIntervalSeconds, 5, 3600)));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<ProductEmbeddingBackfillProcessor>();
                await processor.BackfillMissingOrStaleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Periodic embedding backfill sweep encountered an error; will retry next cycle.");
            }

            if (!await timer.WaitForNextTickAsync(stoppingToken))
                break;
        }
    }
}
