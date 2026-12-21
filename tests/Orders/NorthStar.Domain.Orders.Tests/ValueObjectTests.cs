using NorthStar.Domain.Orders.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Orders.Tests;

public sealed class ValueObjectTests
{
    [Fact]
    public void Strongly_typed_ids_reject_empty_guid()
    {
        Assert.Throws<ArgumentException>(() => OrderId.From(Guid.Empty));
        Assert.Throws<ArgumentException>(() => OrderItemId.From(Guid.Empty));

        var orderId = OrderId.New();
        Assert.Equal(orderId, OrderId.From(orderId.Value));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" leading")]
    [InlineData("trailing ")]
    public void CustomerId_rejects_blank_or_untrimmed_values(string invalid)
    {
        Assert.ThrowsAny<ArgumentException>(() => CustomerId.From(invalid));
    }

    [Fact]
    public void CustomerId_rejects_values_exceeding_max_length()
    {
        Assert.Throws<ArgumentException>(() => CustomerId.From(new string('a', CustomerId.MaxLength + 1)));
        var valid = CustomerId.From("user-123");
        Assert.Equal("user-123", valid.Value);
    }

    [Fact]
    public void OrderNumber_normalizes_to_uppercase_and_validates_characters()
    {
        var num = OrderNumber.From(" ns-20261129-ab12cd34 ");
        Assert.Equal("NS-20261129-AB12CD34", num.Value);

        Assert.Throws<ArgumentException>(() => OrderNumber.From("NS 1234"));
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderNumber.From(new string('A', OrderNumber.MaxLength + 1)));

        var generated = OrderNumber.Generate(new DateTime(2026, 11, 29, 10, 0, 0, DateTimeKind.Utc), Guid.NewGuid());
        Assert.StartsWith("NS-20261129-", generated.Value);
    }

    [Fact]
    public void Currency_and_Money_enforce_iso_code_precision_and_currency_matching()
    {
        var usd = Currency.From(" usd ");
        var eur = Currency.From("EUR");
        Assert.Equal("USD", usd.Code);
        Assert.Throws<ArgumentException>(() => Currency.From("US"));
        Assert.Throws<ArgumentException>(() => Currency.From("12A"));

        var price = Money.From(10.005m, usd);
        Assert.Equal(10.00m, price.Amount); // MidpointRounding.ToEven

        var sum = Money.From(10.50m, usd) + Money.From(4.25m, usd);
        Assert.Equal(14.75m, sum.Amount);

        var diff = sum - Money.From(4.75m, usd);
        Assert.Equal(10.00m, diff.Amount);

        var multiplied = Money.From(19.99m, usd) * 3;
        Assert.Equal(59.97m, multiplied.Amount);

        Assert.Throws<ArgumentOutOfRangeException>(() => Money.From(-0.01m, usd));
        Assert.Throws<InvalidOperationException>(() => Money.From(5m, usd) - Money.From(10m, usd));
        Assert.Throws<InvalidOperationException>(() => Money.From(5m, usd) + Money.From(5m, eur));
        Assert.Throws<InvalidOperationException>(() => Money.From(5m, usd) - Money.From(1m, eur));
    }

    [Fact]
    public void Address_trims_fields_and_validates_required_values()
    {
        var address = Address.Create("  Jane Doe ", " 123 Main St ", " Cairo ", " 11511 ", " Egypt ", " Apt 4 ", "  ", " +201000000000 ");
        Assert.Equal("Jane Doe", address.RecipientName);
        Assert.Equal("123 Main St", address.Line1);
        Assert.Equal("Apt 4", address.Line2);
        Assert.Null(address.StateOrProvince);
        Assert.Equal("+201000000000", address.Phone);

        Assert.ThrowsAny<ArgumentException>(() => Address.Create("", "123 Main", "Cairo", "11511", "Egypt"));
    }

    [Fact]
    public void ProductSnapshot_computes_effective_sku_and_rejects_empty_ids()
    {
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var withVariant = ProductSnapshot.Create(productId, variantId, "Jacket", "JKT-01", "JKT-01-L-BLK", "L", "Black", null);
        Assert.Equal("JKT-01-L-BLK", withVariant.EffectiveSku);

        var withoutVariant = ProductSnapshot.Create(productId, null, "Beanie", "BN-01");
        Assert.Equal("BN-01", withoutVariant.EffectiveSku);

        Assert.Throws<ArgumentException>(() => ProductSnapshot.Create(Guid.Empty, null, "Bad", "SKU"));
        Assert.Throws<ArgumentException>(() => ProductSnapshot.Create(productId, Guid.Empty, "Bad", "SKU"));
    }
}
