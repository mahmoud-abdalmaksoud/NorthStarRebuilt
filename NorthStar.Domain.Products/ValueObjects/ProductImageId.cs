namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductImageId
{
    public Guid Value { get; }

    private ProductImageId(Guid value) => Value = value;

    public static ProductImageId New() => new(Guid.NewGuid());

    public static ProductImageId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A product image id cannot be empty.");
        }

        return new ProductImageId(value);
    }

    public override string ToString() => Value.ToString();
}

