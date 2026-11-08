namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductName
{
    public const int MaxLength = 200;

    public string Value { get; }

    private ProductName(string value) => Value = value;

    public static ProductName From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();

        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A product name cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new ProductName(normalized);
    }

    public override string ToString() => Value;
}
