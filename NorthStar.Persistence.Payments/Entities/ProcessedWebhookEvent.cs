namespace NorthStar.Persistence.Payments.Entities;

public sealed class ProcessedWebhookEvent
{
    private ProcessedWebhookEvent()
    {
        Provider = null!;
        ProviderEventId = null!;
        EventType = null!;
        Outcome = null!;
    }

    public ProcessedWebhookEvent(
        string provider,
        string providerEventId,
        string eventType,
        Guid? paymentId,
        Guid? orderId,
        string outcome,
        DateTime processedAt)
    {
        Provider = provider;
        ProviderEventId = providerEventId;
        EventType = eventType;
        PaymentId = paymentId;
        OrderId = orderId;
        Outcome = outcome;
        ProcessedAt = DateTime.SpecifyKind(processedAt, DateTimeKind.Utc);
    }

    public string Provider { get; private set; }
    public string ProviderEventId { get; private set; }
    public string EventType { get; private set; }
    public Guid? PaymentId { get; private set; }
    public Guid? OrderId { get; private set; }
    public string Outcome { get; private set; }
    public DateTime ProcessedAt { get; private set; }
}
