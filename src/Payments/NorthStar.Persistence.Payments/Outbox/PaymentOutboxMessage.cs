namespace NorthStar.Persistence.Payments.Outbox;

public sealed class PaymentOutboxMessage
{
    private PaymentOutboxMessage()
    {
        EventType = null!;
        Payload = null!;
    }

    public PaymentOutboxMessage(Guid id, string eventType, string payload, DateTime occurredAt)
    {
        Id = id;
        EventType = eventType;
        Payload = payload;
        OccurredAt = DateTime.SpecifyKind(occurredAt, DateTimeKind.Utc);
    }

    public Guid Id { get; private set; }
    public string EventType { get; private set; }
    public string Payload { get; private set; }
    public DateTime OccurredAt { get; private set; }
    public DateTime? ProcessedAt { get; private set; }
    public int RetryCount { get; private set; }
    public string? LastError { get; private set; }

    public void MarkProcessed(DateTime utcNow)
    {
        ProcessedAt = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);
        LastError = null;
    }

    public void MarkFailed(string error)
    {
        RetryCount++;
        LastError = error.Length > 1000 ? error[..1000] : error;
    }
}
