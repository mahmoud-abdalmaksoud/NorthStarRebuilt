using Elastic.Clients.Elasticsearch;
using Elastic.Clients.Elasticsearch.IndexManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchHealthCheck(
    IOptions<ElasticsearchOptions> options,
    IOptions<SemanticSearchOptions>? semanticOptions = null,
    EmbeddingCircuitBreaker? circuitBreaker = null,
    ProductEmbeddingDiagnostics? embeddingDiagnostics = null,
    ElasticsearchClient? client = null) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var cfg = options.Value;
        if (!cfg.Enabled || client is null)
            return HealthCheckResult.Healthy("Elasticsearch product search is disabled.");

        try
        {
            var health = await client.Cluster.HealthAsync(cancellationToken: cancellationToken);
            if (!health.IsValidResponse)
            {
                return HealthCheckResult.Degraded(
                    $"Elasticsearch health check failed (HTTP {health.ApiCallDetails.HttpStatusCode}).");
            }

            var semantic = semanticOptions?.Value;
            var data = new Dictionary<string, object>
            {
                ["cluster"] = health.ClusterName ?? string.Empty,
                ["status"] = health.Status.ToString(),
                ["nodes"] = health.NumberOfNodes,
                ["alias"] = cfg.IndexAlias,
                ["semanticEnabled"] = semantic?.Enabled ?? false,
                ["embeddingProvider"] = semantic?.Enabled == true ? semantic.Provider : "disabled",
                ["embeddingModel"] = semantic?.Enabled == true ? semantic.ModelVersionKey : "disabled",
                ["embeddingCircuitOpen"] = circuitBreaker?.IsOpen ?? false,
                ["embeddingBackgroundSucceeded"] = embeddingDiagnostics?.SucceededCount ?? 0L,
                ["embeddingBackgroundFailed"] = embeddingDiagnostics?.FailedCount ?? 0L,
                ["embeddingPendingRecovery"] = embeddingDiagnostics?.CurrentlyFailedProductCount ?? 0
            };

            return health.Status == Elastic.Clients.Elasticsearch.HealthStatus.Red
                ? HealthCheckResult.Degraded("Elasticsearch cluster status is red.", data: data)
                : HealthCheckResult.Healthy($"Elasticsearch cluster '{health.ClusterName}' is {health.Status}.", data: data);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return HealthCheckResult.Degraded("Elasticsearch is currently unreachable; SQL fallback active.", ex);
        }
    }
}

internal sealed class ElasticsearchStartupHostedService(
    IServiceScopeFactory scopeFactory,
    IOptions<ElasticsearchOptions> options,
    ILogger<ElasticsearchStartupHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var cfg = options.Value;
        if (!cfg.Enabled || !cfg.AutoIndexOnStartup)
            return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var client = scope.ServiceProvider.GetRequiredService<ElasticsearchClient>();
            var indexer = scope.ServiceProvider.GetRequiredService<IProductSearchIndexer>();

            var aliasExists = await client.Indices.ExistsAliasAsync(
                new ExistsAliasRequest(Names.Parse(cfg.IndexAlias)),
                cancellationToken);

            if (!aliasExists.Exists)
            {
                logger.LogInformation("Elasticsearch alias {Alias} not found on startup; running initial product index.", cfg.IndexAlias);
                await indexer.ReindexAllAsync(cancellationToken);
                return;
            }

            var countResponse = await client.CountAsync<ProductSearchDocument>(c => c.Indices(cfg.IndexAlias), cancellationToken);
            if (countResponse.IsValidResponse && countResponse.Count == 0)
            {
                logger.LogInformation("Elasticsearch alias {Alias} is empty on startup; running initial product index.", cfg.IndexAlias);
                await indexer.ReindexAllAsync(cancellationToken);
            }
            else if (countResponse.IsValidResponse)
            {
                logger.LogInformation(
                    "Elasticsearch alias {Alias} ready with {DocumentCount} indexed products.",
                    cfg.IndexAlias,
                    countResponse.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Elasticsearch startup initialization did not complete; SQL fallback remains active.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
