namespace NorthStar.Persistence.Catalog.Outbox;

public sealed class CatalogSearchOutboxMessage
{
    public const int DefaultMaxRetries = 5;

    private CatalogSearchOutboxMessage()
    {
        EventType = null!;
        Reason = null!;
    }

    public CatalogSearchOutboxMessage(
        Guid id,
        Guid productId,
        string eventType,
        string reason,
        string? expectedVersion,
        DateTime occurredAtUtc,
        int maxRetries = DefaultMaxRetries)
    {
        Id = id;
        ProductId = productId;
        EventType = eventType;
        Reason = reason.Length > 100 ? reason[..100] : reason;
        ExpectedVersion = expectedVersion is { Length: > 64 } ? expectedVersion[..64] : expectedVersion;
        OccurredAt = DateTime.SpecifyKind(occurredAtUtc, DateTimeKind.Utc);
        NextAttemptAt = OccurredAt;
        RetryCount = 0;
        MaxRetries = Math.Clamp(maxRetries, 1, 20);
    }

    public Guid Id { get; private set; }
    public Guid ProductId { get; private set; }
    public string EventType { get; private set; }
    public string Reason { get; private set; }
    public string? ExpectedVersion { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public DateTime NextAttemptAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public int RetryCount { get; private set; }
    public int MaxRetries { get; private set; }
    public string? LastError { get; private set; }

    public bool IsDeadLettered => ProcessedAt is null && RetryCount >= MaxRetries;

    public void MarkProcessed(DateTime utcNow)
    {
        ProcessedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        LastError = null;
    }

    public void MarkFailed(string error, DateTime nextAttemptUtc)
    {
        RetryCount++;
        LastError = string.IsNullOrWhiteSpace(error)
            ? "Unknown synchronization failure."
            : (error.Length > 2000 ? error[..2000] : error);
        NextAttemptAt = DateTime.SpecifyKind(nextAttemptUtc, DateTimeKind.Utc);
    }

    public void ResetForRetry(DateTime utcNow)
    {
        ProcessedAt = null;
        RetryCount = 0;
        LastError = null;
        NextAttemptAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
    }
}
