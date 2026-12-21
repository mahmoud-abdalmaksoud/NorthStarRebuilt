namespace NorthStar.Persistence.Orders.Entities;

public sealed class ProcessedPaymentEvent
{
    private ProcessedPaymentEvent()
    {
        Provider = null!;
        ProviderEventId = null!;
        EventType = null!;
    }

    public ProcessedPaymentEvent(string provider, string providerEventId, string eventType, Guid? orderId, DateTime processedAt)
    {
        Provider = provider;
        ProviderEventId = providerEventId;
        EventType = eventType;
        OrderId = orderId;
        ProcessedAt = DateTime.SpecifyKind(processedAt, DateTimeKind.Utc);
    }

    public string Provider { get; private set; }
    public string ProviderEventId { get; private set; }
    public string EventType { get; private set; }
    public Guid? OrderId { get; private set; }
    public DateTime ProcessedAt { get; private set; }
}
