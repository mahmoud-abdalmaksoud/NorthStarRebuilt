namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductImageUrl
{
    public const int MaxLength = 2048;

    public string Value { get; }

    private ProductImageUrl(string value) => Value = value;

    public static ProductImageUrl From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();

        if (normalized.Length > MaxLength ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("A product image URL must be an absolute HTTP or HTTPS URL of at most 2048 characters.", nameof(value));
        }

        return new ProductImageUrl(normalized);
    }

    public override string ToString() => Value;
}

