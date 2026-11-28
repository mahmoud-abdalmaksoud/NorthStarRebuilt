namespace NorthStar.Persistence.Inventory.Outbox;

public sealed class InventoryOutboxMessage
{
    private InventoryOutboxMessage()
    {
        EventType = null!;
        Payload = null!;
    }

    public InventoryOutboxMessage(Guid id, string eventType, string payload, DateTime occurredAt)
    {
        Id = id;
        EventType = eventType;
        Payload = payload;
        OccurredAt = DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc);
        RetryCount = 0;
    }

    public Guid Id { get; private set; }
    public string EventType { get; private set; }
    public string Payload { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public int RetryCount { get; private set; }
    public string? Error { get; private set; }

    public void MarkProcessed(DateTime utcNow)
    {
        ProcessedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        Error = null;
    }

    public void MarkFailed(string error)
    {
        RetryCount++;
        Error = error.Length > 2000 ? error[..2000] : error;
    }
}
