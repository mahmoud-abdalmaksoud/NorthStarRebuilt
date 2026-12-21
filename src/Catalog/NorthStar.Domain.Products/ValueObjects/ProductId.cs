namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductId
{
    public Guid Value { get; }

    private ProductId(Guid value) => Value = value;

    public static ProductId New() => new(Guid.NewGuid());

    public static ProductId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A product id cannot be empty.");
        }

        return new ProductId(value);
    }

    public override string ToString() => Value.ToString();
}
