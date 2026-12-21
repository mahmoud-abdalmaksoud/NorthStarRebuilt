using NorthStar.Domain.Payments.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Payments.Tests;

public sealed class CurrencyAndMoneyTests
{
    [Theory]
    [InlineData("usd", "USD", 2, 100)]
    [InlineData("EGP", "EGP", 2, 100)]
    [InlineData("jpy", "JPY", 0, 1)]
    [InlineData("kwd", "KWD", 3, 1000)]
    public void Currency_normalizes_code_and_resolves_minor_unit_precision(
        string raw, string expectedCode, int expectedDecimals, long expectedFactor)
    {
        var currency = Currency.From(raw);
        Assert.Equal(expectedCode, currency.Code);
        Assert.Equal(expectedDecimals, currency.DecimalPlaces);
        Assert.Equal(expectedFactor, currency.MinorUnitMultiplier);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("US")]
    [InlineData("USDD")]
    [InlineData("12A")]
    public void Currency_rejects_invalid_codes(string? invalid)
    {
        Assert.Throws<ArgumentException>(() => Currency.From(invalid));
    }

    [Fact]
    public void Money_converts_accurately_to_and_from_minor_units()
    {
        var usd = Money.From(155.52m, Currency.Usd);
        Assert.Equal(15552L, usd.ToMinorUnits());
        Assert.Equal(usd, Money.FromMinorUnits(15552L, Currency.Usd));

        var jpy = Money.From(1500m, Currency.From("JPY"));
        Assert.Equal(1500L, jpy.ToMinorUnits());
        Assert.Equal(jpy, Money.FromMinorUnits(1500L, Currency.From("JPY")));

        var kwd = Money.From(12.345m, Currency.From("KWD"));
        Assert.Equal(12345L, kwd.ToMinorUnits());
        Assert.Equal(kwd, Money.FromMinorUnits(12345L, Currency.From("KWD")));
    }

    [Fact]
    public void Currency_ToMinorUnits_rejects_excess_fractional_precision()
    {
        Assert.Throws<ArgumentException>(() => Currency.Usd.ToMinorUnits(10.125m));
        Assert.Throws<ArgumentException>(() => Currency.From("JPY").ToMinorUnits(10.5m));
    }
}
