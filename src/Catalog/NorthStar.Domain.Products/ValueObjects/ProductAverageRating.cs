namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductAverageRating
{
    public const decimal Minimum = 0m;
    public const decimal Maximum = 5m;

    public decimal Value { get; }

    private ProductAverageRating(decimal value) => Value = value;

    public static ProductAverageRating Zero => new(Minimum);

    public static ProductAverageRating From(decimal value)
    {
        if (value is < Minimum or > Maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value),
                value,
                $"An average rating must be between {Minimum} and {Maximum}.");
        }

        return new ProductAverageRating(decimal.Round(value, 2, MidpointRounding.ToEven));
    }

    public override string ToString() => Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}
