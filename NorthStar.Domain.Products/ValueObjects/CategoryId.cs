namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct CategoryId
{
    public Guid Value { get; }

    private CategoryId(Guid value) => Value = value;

    public static CategoryId New() => new(Guid.NewGuid());

    public static CategoryId From(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, "A category id cannot be empty.");
        }

        return new CategoryId(value);
    }

    public override string ToString() => Value.ToString();
}

