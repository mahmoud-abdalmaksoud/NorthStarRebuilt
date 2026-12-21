namespace NorthStar.Application.Catalog.Abstractions;

public static class CatalogSearchOutboxEventTypes
{
    public const string ProductUpsert = "ProductUpsert";
    public const string ProductDelete = "ProductDelete";
    public const string EmbeddingRefresh = "EmbeddingRefresh";
}

/// <summary>
/// Durable SQL Server transactional outbox writer for Catalog search and semantic embedding synchronization.
/// Callers enqueue within the same CatalogDbContext transaction as the business mutation so synchronization
/// jobs are atomic with SQL Server writes and survive process crashes and restarts.
/// </summary>
public interface ICatalogSearchOutbox
{
    void EnqueueProductSync(Guid productId, string eventType, string reason, string? expectedVersion = null);
}

public sealed class NullCatalogSearchOutbox : ICatalogSearchOutbox
{
    public static NullCatalogSearchOutbox Instance { get; } = new();

    private NullCatalogSearchOutbox()
    {
    }

    public void EnqueueProductSync(Guid productId, string eventType, string reason, string? expectedVersion = null)
    {
    }
}

public sealed record SearchReconciliationReportDto(
    DateTime RanAtUtc,
    int ActiveSqlProducts,
    int IndexedEsDocuments,
    int EmbeddedDocuments,
    int MissingDocuments,
    int MissingEmbeddings,
    int OutdatedEmbeddings,
    int ModelMismatchEmbeddings,
    int OrphanedEsDocuments,
    int EnqueuedRepairs,
    int DeletedOrphans,
    long ElapsedMilliseconds);

public sealed record ProductSearchMaintenanceStatusDto(
    bool ElasticsearchEnabled,
    bool SemanticSearchEnabled,
    string EmbeddingProvider,
    string EmbeddingModelVersion,
    bool EmbeddingCircuitOpen,
    int PendingOutboxJobs,
    int DeadLetteredOutboxJobs,
    long ProcessedOutboxJobs,
    long SucceededEmbeddings,
    long FailedEmbeddings,
    long SkippedUnchangedEmbeddings,
    long EmbeddingApiCalls,
    long EmbeddingApiErrors,
    long EstimatedEmbeddingTokens,
    long QueryEmbeddingCacheHits,
    long QueryEmbeddingCacheMisses,
    DateTime? LastSuccessfulSyncAtUtc,
    SearchReconciliationReportDto? LastReconciliation);

public interface IProductSearchMaintenanceService
{
    Task<ProductSearchMaintenanceStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<SearchReconciliationReportDto> ReconcileNowAsync(CancellationToken cancellationToken = default);
    Task<int> RetryDeadLetteredJobsAsync(CancellationToken cancellationToken = default);
}
