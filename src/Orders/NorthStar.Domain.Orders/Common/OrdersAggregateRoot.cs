namespace NorthStar.Domain.Orders.Common;

public abstract class OrdersAggregateRoot
{
    private readonly List<IOrderDomainEvent> _domainEvents = [];

    public DateTime CreatedAt { get; protected set; }
    public DateTime? UpdatedAt { get; protected set; }

    public IReadOnlyCollection<IOrderDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public void ClearDomainEvents() => _domainEvents.Clear();

    protected void RaiseDomainEvent(IOrderDomainEvent domainEvent)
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

    internal static string ValidateRequiredText(string value, int maxLength, string paramName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, paramName);
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentOutOfRangeException(paramName, $"Value cannot exceed {maxLength} characters.");

        return normalized;
    }

    internal static string? ValidateOptionalText(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var normalized = value.Trim();
        if (normalized.Length > maxLength)
            throw new ArgumentOutOfRangeException(paramName, $"Value cannot exceed {maxLength} characters.");

        return normalized;
    }
}
