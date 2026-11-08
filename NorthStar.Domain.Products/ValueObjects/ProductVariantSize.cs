namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductVariantSize
{
    public const int MaxLength = 50;
    public string Value { get; }

    private ProductVariantSize(string value) => Value = value;

    public static ProductVariantSize From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();
        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A variant size cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new ProductVariantSize(normalized);
    }

    public override string ToString() => Value;
}
