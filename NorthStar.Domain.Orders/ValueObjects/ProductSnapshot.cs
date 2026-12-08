using NorthStar.Domain.Orders.Common;

namespace NorthStar.Domain.Orders.ValueObjects;

/// <summary>
/// Immutable historical snapshot of product and variant metadata captured at order placement.
/// Historical orders never depend on current Catalog state or pricing.
/// </summary>
public sealed record ProductSnapshot
{
    public const int ProductNameMaxLength = 200;
    public const int SkuMaxLength = 64;
    public const int VariantAttributeMaxLength = 64;
    public const int ColorMaxLength = 100;
    public const int ImageUrlMaxLength = 2048;
    public const int CategoryNameMaxLength = 200;

    private ProductSnapshot()
    {
        ProductName = null!;
        ProductSku = null!;
    }

    private ProductSnapshot(
        Guid productId,
        Guid? productVariantId,
        string productName,
        string productSku,
        string? variantSku,
        string? size,
        string? color,
        string? imageUrl,
        Guid? categoryId,
        string? categoryName)
    {
        ProductId = productId;
        ProductVariantId = productVariantId;
        ProductName = productName;
        ProductSku = productSku;
        VariantSku = variantSku;
        Size = size;
        Color = color;
        ImageUrl = imageUrl;
        CategoryId = categoryId;
        CategoryName = categoryName;
    }

    public Guid ProductId { get; private set; }
    public Guid? ProductVariantId { get; private set; }
    public string ProductName { get; private set; }
    public string ProductSku { get; private set; }
    public string? VariantSku { get; private set; }
    public string? Size { get; private set; }
    public string? Color { get; private set; }
    public string? ImageUrl { get; private set; }
    public Guid? CategoryId { get; private set; }
    public string? CategoryName { get; private set; }

    public string EffectiveSku => VariantSku ?? ProductSku;

    public static ProductSnapshot Create(
        Guid productId,
        Guid? productVariantId,
        string productName,
        string productSku,
        string? variantSku = null,
        string? size = null,
        string? color = null,
        string? imageUrl = null,
        Guid? categoryId = null,
        string? categoryName = null)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        if (productVariantId == Guid.Empty)
            throw new ArgumentException("A product variant ID cannot be empty.", nameof(productVariantId));
        if (categoryId == Guid.Empty)
            throw new ArgumentException("A category ID cannot be empty.", nameof(categoryId));

        return new(
            productId,
            productVariantId,
            OrdersAggregateRoot.ValidateRequiredText(productName, ProductNameMaxLength, nameof(productName)),
            OrdersAggregateRoot.ValidateRequiredText(productSku, SkuMaxLength, nameof(productSku)),
            OrdersAggregateRoot.ValidateOptionalText(variantSku, SkuMaxLength, nameof(variantSku)),
            OrdersAggregateRoot.ValidateOptionalText(size, VariantAttributeMaxLength, nameof(size)),
            OrdersAggregateRoot.ValidateOptionalText(color, ColorMaxLength, nameof(color)),
            OrdersAggregateRoot.ValidateOptionalText(imageUrl, ImageUrlMaxLength, nameof(imageUrl)),
            categoryId,
            OrdersAggregateRoot.ValidateOptionalText(categoryName, CategoryNameMaxLength, nameof(categoryName)));
    }
}
