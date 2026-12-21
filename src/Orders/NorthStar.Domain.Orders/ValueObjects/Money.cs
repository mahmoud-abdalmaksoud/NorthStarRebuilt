namespace NorthStar.Domain.Orders.ValueObjects;

public readonly record struct Money
{
    public const decimal MaxAmount = 9999999999999999.99m;

    private Money(decimal amount, Currency currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }
    public Currency Currency { get; }

    public static Money Zero(Currency currency) => new(0m, Currency.From(currency.Code));

    public static Money From(decimal amount, Currency currency)
    {
        var validatedCurrency = Currency.From(currency.Code);
        ArgumentOutOfRangeException.ThrowIfNegative(amount);

        var rounded = decimal.Round(amount, 2, MidpointRounding.ToEven);
        if (rounded > MaxAmount)
            throw new ArgumentOutOfRangeException(nameof(amount), "The monetary amount exceeds the supported precision.");

        return new(rounded, validatedCurrency);
    }

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        var sum = checked(Amount + other.Amount);
        return From(sum, Currency);
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        if (other.Amount > Amount)
            throw new InvalidOperationException("Monetary subtraction cannot result in a negative amount.");

        return From(Amount - other.Amount, Currency);
    }

    public Money Multiply(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(quantity);
        var product = checked(Amount * quantity);
        return From(product, Currency);
    }

    public static Money operator +(Money left, Money right) => left.Add(right);
    public static Money operator -(Money left, Money right) => left.Subtract(right);
    public static Money operator *(Money money, int quantity) => money.Multiply(quantity);

    private void EnsureSameCurrency(Money other)
    {
        var leftCurrency = Currency.From(Currency.Code);
        var rightCurrency = Currency.From(other.Currency.Code);
        if (leftCurrency != rightCurrency)
            throw new InvalidOperationException($"Cannot combine monetary amounts with different currencies ('{leftCurrency}' and '{rightCurrency}').");
    }

    public override string ToString() => $"{Amount:0.00} {Currency}";
}
