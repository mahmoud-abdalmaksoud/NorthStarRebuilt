namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct OrderNumber
{
    public const int MaxLength = 32;

    private OrderNumber(string value) => Value = value;

    public string Value { get; }

    public static OrderNumber From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(value), $"Order number cannot exceed {MaxLength} characters.");

        foreach (var ch in normalized)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch != '-')
                throw new ArgumentException("Order number may contain only ASCII letters, digits, and hyphens.", nameof(value));
        }

        return new(normalized);
    }

    public static OrderNumber Generate(DateTime utcNow, Guid entropy)
    {
        if (entropy == Guid.Empty)
            throw new ArgumentException("Order number entropy cannot be an empty GUID.", nameof(entropy));

        var date = Common.OrdersAggregateRoot.EnsureUtc(utcNow);
        var suffix = entropy.ToString("N")[..8].ToUpperInvariant();
        return new($"NS-{date:yyyyMMdd}-{suffix}");
    }

    public override string ToString() => Value;
}
