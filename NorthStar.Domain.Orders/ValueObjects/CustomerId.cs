namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct CustomerId
{
    public const int MaxLength = 128;

    private CustomerId(string value) => Value = value;

    public string Value { get; }

    public static CustomerId From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length > MaxLength || value != value.Trim())
            throw new ArgumentException($"A customer ID must be at most {MaxLength} characters with no surrounding whitespace.", nameof(value));

        return new(value);
    }

    public override string ToString() => Value;
}
