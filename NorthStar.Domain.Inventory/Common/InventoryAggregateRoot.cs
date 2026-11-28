namespace NorthStar.Domain.Inventory.Common;

public abstract class InventoryAggregateRoot
{
    private readonly List<IInventoryDomainEvent> _domainEvents = [];

    public DateTime CreatedAt { get; protected set; }
    public DateTime? UpdatedAt { get; protected set; }

    public IReadOnlyCollection<IInventoryDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public void ClearDomainEvents() => _domainEvents.Clear();

    protected void RaiseDomainEvent(IInventoryDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }

    protected void Touch(DateTime utcNow)
    {
        var normalized = EnsureUtc(utcNow);
        var previous = UpdatedAt ?? CreatedAt;
        UpdatedAt = normalized > previous ? normalized : previous.AddTicks(1);
    }

    internal static DateTime EnsureUtc(DateTime value)
    {
        if (value == default)
            throw new ArgumentOutOfRangeException(nameof(value), "Timestamp cannot be the default value.");

        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => throw new ArgumentException("Timestamps must specify a DateTimeKind of Utc or Local.", nameof(value))
        };
    }

    internal static string ValidateReason(string reason, int maxLength = 500)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var normalized = reason.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentOutOfRangeException(nameof(reason), $"Reason cannot exceed {maxLength} characters.");

        return normalized;
    }
}
