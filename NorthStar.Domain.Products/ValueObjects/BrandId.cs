namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct BrandId
{
    public Guid Value { get; }

    private BrandId(Guid value) => Value = value;

    public static BrandId New() => new(Guid.NewGuid());

    public static BrandId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A brand id cannot be empty.");
        }

        return new BrandId(value);
    }

    public override string ToString() => Value.ToString();
}

