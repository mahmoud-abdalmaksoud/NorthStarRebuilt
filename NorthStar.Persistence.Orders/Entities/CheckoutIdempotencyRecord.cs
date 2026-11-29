using NorthStar.Application.Orders.Abstractions;

namespace NorthStar.Persistence.Orders.Entities;

public sealed class CheckoutIdempotencyRecord
{
    private CheckoutIdempotencyRecord()
    {
        CustomerId = null!;
        IdempotencyKey = null!;
        RequestHash = null!;
    }

    public CheckoutIdempotencyRecord(
        Guid id,
        string customerId,
        string idempotencyKey,
        string requestHash,
        DateTime createdAt,
        DateTime expiresAt)
    {
        Id = id;
        CustomerId = customerId;
        IdempotencyKey = idempotencyKey;
        RequestHash = requestHash;
        Status = CheckoutIdempotencyStatus.InProgress;
        CreatedAt = DateTime.SpecifyKind(createdAt, DateTimeKind.Utc);
        ExpiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc);
    }

    public Guid Id { get; private set; }
    public string CustomerId { get; private set; }
    public string IdempotencyKey { get; private set; }
    public string RequestHash { get; private set; }
    public CheckoutIdempotencyStatus Status { get; private set; }
    public Guid? OrderId { get; private set; }
    public string? ResponsePayload { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public DateTime ExpiresAt { get; private set; }

    public void MarkInProgress(DateTime utcNow, DateTime expiresAt)
    {
        Status = CheckoutIdempotencyStatus.InProgress;
        UpdatedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        ExpiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc);
    }

    public void Reclaim(string requestHash, DateTime utcNow, DateTime expiresAt)
    {
        RequestHash = requestHash;
        Status = CheckoutIdempotencyStatus.InProgress;
        OrderId = null;
        ResponsePayload = null;
        UpdatedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        ExpiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc);
    }

    public void MarkCompleted(Guid orderId, string responsePayload, DateTime utcNow)
    {
        Status = CheckoutIdempotencyStatus.Completed;
        OrderId = orderId;
        ResponsePayload = responsePayload;
        UpdatedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
    }

    public void MarkFailed(DateTime utcNow)
    {
        Status = CheckoutIdempotencyStatus.Failed;
        UpdatedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
    }

    public CheckoutIdempotencyRecordDto ToDto() => new(
        Id, CustomerId, IdempotencyKey, RequestHash, Status, OrderId, ResponsePayload, CreatedAt, UpdatedAt, ExpiresAt);
}
