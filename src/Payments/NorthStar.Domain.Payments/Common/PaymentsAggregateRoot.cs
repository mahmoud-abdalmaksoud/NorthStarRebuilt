namespace NorthStar.Domain.Payments.Common;

public interface IPaymentDomainEvent
{
    DateTime OccurredAt { get; }
}

public abstract class PaymentsAggregateRoot
{
    private readonly List<IPaymentDomainEvent> _domainEvents = [];

    public DateTime CreatedAt { get; protected set; }
    public DateTime? UpdatedAt { get; protected set; }

    public IReadOnlyList<IPaymentDomainEvent> DomainEvents => _domainEvents.AsReadOnly();

    public void ClearDomainEvents() => _domainEvents.Clear();

    protected void RaiseDomainEvent(IPaymentDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }

    protected void Touch(DateTime utcNow) => UpdatedAt = EnsureUtc(utcNow);

    internal static DateTime EnsureUtc(DateTime value)
    {
        if (value == default)
            throw new ArgumentException("A valid UTC timestamp is required.", nameof(value));

        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
    }

    internal static string ValidateRequiredText(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Value for '{paramName}' cannot be empty.", paramName);

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"Value for '{paramName}' cannot exceed {maxLength} characters.", paramName);

        return trimmed;
    }

    internal static string? ValidateOptionalText(string? value, int maxLength, string paramName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
            throw new ArgumentException($"Value for '{paramName}' cannot exceed {maxLength} characters.", paramName);

        return trimmed;
    }
}
