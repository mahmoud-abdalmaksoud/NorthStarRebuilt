namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductVariantId
{
    public Guid Value { get; }

    private ProductVariantId(Guid value) => Value = value;

    public static ProductVariantId New() => new(Guid.NewGuid());

    public static ProductVariantId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A product variant id cannot be empty.");
        }

        return new ProductVariantId(value);
    }

    public override string ToString() => Value.ToString();
}

