namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductVariantStockQuantity
{
    public int Value { get; }

    private ProductVariantStockQuantity(int value) => Value = value;

    public static ProductVariantStockQuantity From(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        return new ProductVariantStockQuantity(value);
    }

    public ProductVariantStockQuantity IncreaseBy(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        return From(checked(Value + quantity));
    }

    public ProductVariantStockQuantity DecreaseBy(int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        if (quantity > Value)
        {
            throw new InvalidOperationException("There is insufficient stock for this variant.");
        }

        return From(Value - quantity);
    }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
