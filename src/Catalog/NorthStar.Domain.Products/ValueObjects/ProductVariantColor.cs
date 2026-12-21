namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductVariantColor
{
    public const int MaxLength = 100;
    public string Value { get; }

    private ProductVariantColor(string value) => Value = value;

    public static ProductVariantColor From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();
        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A variant color cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new ProductVariantColor(normalized);
    }

    public override string ToString() => Value;
}
