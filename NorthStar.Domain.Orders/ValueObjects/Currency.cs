namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct Currency
{
    public const int CodeLength = 3;

    public static readonly Currency Usd = new("USD");

    private Currency(string code) => Code = code;

    public string Code { get; }

    public static Currency From(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != CodeLength || !normalized.All(char.IsAsciiLetter))
            throw new ArgumentException("Currency must be a valid 3-letter ISO 4217 code.", nameof(code));

        return new(normalized);
    }

    public override string ToString() => Code;
}
