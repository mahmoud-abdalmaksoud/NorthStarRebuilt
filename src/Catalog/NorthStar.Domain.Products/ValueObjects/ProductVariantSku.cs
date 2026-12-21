namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductVariantSku
{
    public const int MaxLength = ProductSku.MaxLength;
    public string Value { get; }

    private ProductVariantSku(string value) => Value = value;

    public static ProductVariantSku From(string value) => new(ProductSku.From(value).Value);

    public override string ToString() => Value;
}
