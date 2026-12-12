using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ElasticsearchProductSynchronizer(
    ElasticsearchClient client,
    IProductSearchSource source,
    IProductSearchIndexer indexer,
    IOptions<ElasticsearchOptions> options,
    ILogger<ElasticsearchProductSynchronizer> logger) : IProductSearchSynchronizer
{
    private static volatile bool _indexEnsured;
    private readonly ElasticsearchOptions _options = options.Value;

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
        var response = await client.IndexAsync(doc, idx => idx
            .Index(_options.IndexAlias)
            .Id(productId.ToString("D"))
            .Refresh(Refresh.WaitFor),
            cancellationToken);

        if (!response.IsValidResponse)
        {
            logger.LogWarning(
                "Failed to sync product {ProductId} to Elasticsearch alias {Alias}: {Debug}",
                productId,
                _options.IndexAlias,
                response.DebugInformation);
        }
        else
        {
            logger.LogDebug("Synchronized product {ProductId} to Elasticsearch alias {Alias}.", productId, _options.IndexAlias);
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
}
