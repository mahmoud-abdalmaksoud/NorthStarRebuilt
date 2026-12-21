namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct CategoryName
{
    public const int MaxLength = 200;

    public string Value { get; }

    private CategoryName(string value) => Value = value;

    public static CategoryName From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();

        if (normalized.Length > MaxLength)
        {
            throw new ArgumentException($"A category name cannot exceed {MaxLength} characters.", nameof(value));
        }

        return new CategoryName(normalized);
    }

    public override string ToString() => Value;
}

