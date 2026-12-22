namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductPrice
{
    public decimal Value { get; }

    private ProductPrice(decimal value) => Value = value;

    public static ProductPrice From(decimal value)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A product  price cannot be negative.");
        }

        return new ProductPrice(decimal.Round(value, 2, MidpointRounding.ToEven));
    }

    public override string ToString() => Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
}
