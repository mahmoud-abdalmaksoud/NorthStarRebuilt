namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductDescription
{
    public const int MaxLength = 2000;

    public string Value { get; }

    private ProductDescription(string value) => Value = value;

    public static ProductDescription From(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;

        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A product description cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new ProductDescription(normalized);
    }

    public override string ToString() => Value;
}
