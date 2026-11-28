namespace NorthStar.Domain.Inventory.ValueObjects;

public readonly record struct StockActor
{
    public const int MaxLength = 128;

    public static readonly StockActor System = new("system");

    private StockActor(string value) => Value = value;

    public string Value { get; }

    public static StockActor From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();
        if (normalized.Length > MaxLength)
            throw new ArgumentOutOfRangeException(nameof(value), $"Actor ID cannot exceed {MaxLength} characters.");

        return new(normalized);
    }

    public override string ToString() => Value ?? string.Empty;
}
