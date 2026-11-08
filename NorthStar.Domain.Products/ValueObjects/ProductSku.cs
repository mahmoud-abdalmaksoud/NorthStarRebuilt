using System.Text.RegularExpressions;

namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductSku
{
    public const int MaxLength = 50;

    public string Value { get; }

    private ProductSku(string value) => Value = value;

    public static ProductSku From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim().ToUpperInvariant();

        if (normalized.Length > MaxLength || !Regex.IsMatch(normalized, "^[A-Z0-9][A-Z0-9-]*$"))
        {
            throw new ArgumentException("A SKU must contain only letters, numbers, and hyphens, and must start with a letter or number.", nameof(value));
        }

        return new ProductSku(normalized);
    }

    public override string ToString() => Value;
}
