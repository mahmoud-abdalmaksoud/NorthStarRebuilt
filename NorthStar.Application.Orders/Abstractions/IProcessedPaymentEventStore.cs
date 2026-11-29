namespace NorthStar.Application.Orders.Abstractions;

public interface IProcessedPaymentEventStore
{
    Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken cancellationToken);

    /// <summary>
    /// Stages a processed payment event record inside the active Orders unit-of-work transaction
    /// so webhook deduplication commits atomically with the order state transition.
    /// </summary>
    void Stage(
        string provider,
        string providerEventId,
        string eventType,
        Guid? orderId,
        DateTime processedAt);

    Task<bool> TryRecordAsync(
        string provider,
        string providerEventId,
        string eventType,
        Guid? orderId,
        DateTime processedAt,
        CancellationToken cancellationToken);
}
