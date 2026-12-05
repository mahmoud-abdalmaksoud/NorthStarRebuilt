namespace NorthStar.Domain.Payments.ValueObjects;

public readonly record struct Money
{
    public decimal Amount { get; }
    public Currency Currency { get; }

    private Money(decimal amount, Currency currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public static Money From(decimal amount, Currency currency)
    {
        var validatedCurrency = Currency.From(currency.Code);
        if (amount < 0m)
            throw new ArgumentOutOfRangeException(nameof(amount), "Monetary amount cannot be negative.");

        var rounded = decimal.Round(amount, validatedCurrency.DecimalPlaces, MidpointRounding.AwayFromZero);
        return new Money(rounded, validatedCurrency);
    }

    public static Money FromMinorUnits(long minorUnits, Currency currency)
    {
        var validatedCurrency = Currency.From(currency.Code);
        return new Money(validatedCurrency.FromMinorUnits(minorUnits), validatedCurrency);
    }

    public long ToMinorUnits() => Currency.ToMinorUnits(Amount);

    public override string ToString() => $"{Amount:0.00} {Currency.Code}";
}
