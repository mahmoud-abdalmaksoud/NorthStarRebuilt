namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductReviewComment
{
    public const int MaxLength = 500;

    public string Value { get; }

    private ProductReviewComment(string value) => Value = value;

    public static ProductReviewComment From(string? value)
    {
        var normalized = value?.Trim() ?? string.Empty;

        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A review comment cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new ProductReviewComment(normalized);
    }

    public override string ToString() => Value;
}

