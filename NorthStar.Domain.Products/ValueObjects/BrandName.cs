namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct BrandName
{
    public const int MaxLength = 200;

    public string Value { get; }

    private BrandName(string value) => Value = value;

    public static BrandName From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();

        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A brand name cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new BrandName(normalized);
    }

    public override string ToString() => Value;
}

