namespace NorthStar.Application.Orders.Abstractions;

public enum CheckoutIdempotencyStatus
{
    InProgress = 1,
    Completed = 2,
    Failed = 3
}

public sealed record CheckoutIdempotencyRecordDto(
    Guid Id,
    string CustomerId,
    string IdempotencyKey,
    string RequestHash,
    CheckoutIdempotencyStatus Status,
    Guid? OrderId,
    string? ResponsePayload,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    DateTime ExpiresAt);

public enum IdempotencyClaimOutcome
{
    Acquired = 1,
    Completed = 2,
    InProgress = 3,
    HashMismatch = 4
}

public sealed record IdempotencyClaimResult(
    IdempotencyClaimOutcome Outcome,
    CheckoutIdempotencyRecordDto? ExistingRecord = null);

public interface ICheckoutIdempotencyStore
{
    Task<IdempotencyClaimResult> TryAcquireAsync(
        string customerId,
        string idempotencyKey,
        string requestHash,
        DateTime utcNow,
        DateTime staleInProgressBeforeUtc,
        DateTime expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Stages completion of the idempotency record inside the active Orders unit-of-work transaction
    /// so order payment-intent attachment and idempotency completion commit atomically.
    /// </summary>
    Task StageCompletedAsync(
        string customerId,
        string idempotencyKey,
        Guid orderId,
        string responsePayload,
        DateTime utcNow,
        CancellationToken cancellationToken);

    Task MarkCompletedAsync(
        string customerId,
        string idempotencyKey,
        Guid orderId,
        string responsePayload,
        DateTime utcNow,
        CancellationToken cancellationToken);

    Task MarkFailedAsync(
        string customerId,
        string idempotencyKey,
        DateTime utcNow,
        CancellationToken cancellationToken);
}
