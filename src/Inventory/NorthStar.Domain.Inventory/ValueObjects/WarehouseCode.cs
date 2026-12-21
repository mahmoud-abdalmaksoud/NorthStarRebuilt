namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct WarehouseCode
{
    public const int MinLength = 2;
    public const int MaxLength = 32;

    private WarehouseCode(string value) => Value = value;

    public string Value { get; }

    public static WarehouseCode From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim().ToUpperInvariant();
        if (normalized.Length is < MinLength or > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(value),
                $"A warehouse code must be between {MinLength} and {MaxLength} characters.");

        foreach (var ch in normalized)
        {
            var isValid = (ch is >= 'A' and <= 'Z') || (ch is >= '0' and <= '9') || ch is '-' or '_';
            if (!isValid)
                throw new ArgumentException("A warehouse code may contain only ASCII letters, digits, hyphens, and underscores.", nameof(value));
        }

        return new(normalized);
    }

    public override string ToString() => Value ?? string.Empty;
}
