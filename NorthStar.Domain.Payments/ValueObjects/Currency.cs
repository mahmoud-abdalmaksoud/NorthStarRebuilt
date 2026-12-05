namespace NorthStar.Domain.Payments.ValueObjects;

public readonly record struct Currency
{
    public const int CodeLength = 3;

    // Stripe zero-decimal currencies (https://docs.stripe.com/currencies#zero-decimal)
    private static readonly HashSet<string> ZeroDecimalCurrencies = new(StringComparer.Ordinal)
    {
        "BIF", "CLP", "DJF", "GNF", "JPY", "KMF", "KRW", "MGA",
        "PYG", "RWF", "UGX", "VND", "VUV", "XAF", "XOF", "XPF"
    };

    // Stripe three-decimal currencies (https://docs.stripe.com/currencies#three-decimal)
    private static readonly HashSet<string> ThreeDecimalCurrencies = new(StringComparer.Ordinal)
    {
        "BHD", "JOD", "KWD", "OMR", "TND"
    };

    public static Currency Usd => new("USD");
    public static Currency Egp => new("EGP");

    public string Code { get; }

    private Currency(string code) => Code = code;

    public int DecimalPlaces => ZeroDecimalCurrencies.Contains(Code) ? 0
        : ThreeDecimalCurrencies.Contains(Code) ? 3
        : 2;

    public long MinorUnitMultiplier => DecimalPlaces switch
    {
        0 => 1L,
        3 => 1000L,
        _ => 100L
    };

    public static Currency From(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ArgumentException("Currency code is required.", nameof(code));

        var normalized = code.Trim().ToUpperInvariant();
        if (normalized.Length != CodeLength || !normalized.All(char.IsAsciiLetter))
            throw new ArgumentException($"Currency code '{code}' must be a 3-letter ISO code.", nameof(code));

        return new Currency(normalized);
    }

    public long ToMinorUnits(decimal amount)
    {
        if (amount < 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), "Amount cannot be negative.");

        var scaled = amount * MinorUnitMultiplier;
        var rounded = decimal.Round(scaled, 0, MidpointRounding.AwayFromZero);
        if (scaled != rounded)
            throw new ArgumentException(
                $"Amount '{amount}' has more decimal precision than currency '{Code}' supports ({DecimalPlaces} decimal places).",
                nameof(amount));

        return (long)rounded;
    }

    public decimal FromMinorUnits(long minorUnits)
    {
        if (minorUnits < 0)
            throw new ArgumentOutOfRangeException(nameof(minorUnits), "Minor units cannot be negative.");

        return decimal.Round((decimal)minorUnits / MinorUnitMultiplier, DecimalPlaces, MidpointRounding.AwayFromZero);
    }

    public override string ToString() => Code;
}
