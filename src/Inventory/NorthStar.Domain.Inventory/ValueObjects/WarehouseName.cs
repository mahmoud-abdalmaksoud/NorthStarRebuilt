namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct WarehouseName
{
    public const int MaxLength = 120;

    private WarehouseName(string value) => Value = value;

    public string Value { get; }

    public static WarehouseName From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();
        if (normalized.Length > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(value),
                $"A warehouse name cannot exceed {MaxLength} characters.");

        return new(normalized);
    }

    public override string ToString() => Value ?? string.Empty;
}
