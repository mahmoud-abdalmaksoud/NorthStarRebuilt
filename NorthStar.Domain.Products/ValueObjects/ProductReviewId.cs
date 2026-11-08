namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductReviewId
{
    public Guid Value { get; }

    private ProductReviewId(Guid value) => Value = value;

    public static ProductReviewId New() => new(Guid.NewGuid());

    public static ProductReviewId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A product review id cannot be empty.");
        }

        return new ProductReviewId(value);
    }

    public override string ToString() => Value.ToString();
}

