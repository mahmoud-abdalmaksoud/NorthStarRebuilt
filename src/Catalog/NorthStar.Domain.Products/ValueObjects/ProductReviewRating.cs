namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductReviewRating
{
    public const int Minimum = 1;
    public const int Maximum = 5;

    public int Value { get; }

    private ProductReviewRating(int value) => Value = value;

    public static ProductReviewRating From(int value)
    {
        if (value is < Minimum or > Maximum)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A review rating must be between 1 and 5.");
        }

        return new ProductReviewRating(value);
    }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

