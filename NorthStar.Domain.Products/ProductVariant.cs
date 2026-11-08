using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class ProductVariant
{
    private readonly List<ProductImage> _variantImages = [];

    private ProductVariant()
    {
    }

    private ProductVariant(ProductVariantId id, ProductId productId, ProductVariantSize size,
        ProductVariantColor color, ProductVariantSku variantSku,
        ProductVariantStockQuantity stockQuantity, ProductPrice? priceOverride)
    {
        Id = ProductVariantId.From(id.Value);
        ProductId = ProductId.From(productId.Value);
        Size = ProductVariantSize.From(size.Value);
        Color = ProductVariantColor.From(color.Value);
        VariantSKU = ProductVariantSku.From(variantSku.Value);
        StockQuantity = ProductVariantStockQuantity.From(stockQuantity.Value);
        PriceOverride = ValidatePriceOverride(priceOverride);
        IsActive = true;
        CreatedAt = DateTime.UtcNow;
    }

    public ProductVariantId Id { get; private set; }
    public ProductId ProductId { get; private set; }
    public ProductVariantSize Size { get; private set; }
    public ProductVariantColor Color { get; private set; }
    public ProductVariantSku VariantSKU { get; private set; }
    public ProductVariantStockQuantity StockQuantity { get; private set; }
    public ProductPrice? PriceOverride { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyCollection<ProductImage> VariantImages => _variantImages.AsReadOnly();

    public static ProductVariant Create(ProductVariantId id, ProductId productId,
        ProductVariantSize size, ProductVariantColor color, ProductVariantSku variantSku,
        ProductVariantStockQuantity stockQuantity, ProductPrice? priceOverride = null) =>
        new(id, productId, size, color, variantSku, stockQuantity, priceOverride);

    // Changes go through Product so SKU uniqueness and image ownership stay consistent.
    internal void ChangeDetails(ProductVariantSize size, ProductVariantColor color,
        ProductVariantSku variantSku, ProductPrice? priceOverride)
    {
        var validatedSize = ProductVariantSize.From(size.Value);
        var validatedColor = ProductVariantColor.From(color.Value);
        var validatedSku = ProductVariantSku.From(variantSku.Value);
        var validatedPrice = ValidatePriceOverride(priceOverride);

        Size = validatedSize;
        Color = validatedColor;
        VariantSKU = validatedSku;
        PriceOverride = validatedPrice;
        Touch();
    }

    internal void Restock(int quantity)
    {
        StockQuantity = StockQuantity.IncreaseBy(quantity);
        Touch();
    }

    internal void ReduceStock(int quantity)
    {
        StockQuantity = StockQuantity.DecreaseBy(quantity);
        Touch();
    }

    internal void AddImage(ProductImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.ProductId != ProductId)
        {
            throw new InvalidOperationException("The image belongs to a different product.");
        }

        if (_variantImages.Any(existing => existing.Id == image.Id))
        {
            throw new InvalidOperationException("This image is already assigned to the variant.");
        }

        _variantImages.Add(image);
        Touch();
    }

    internal bool RemoveImage(ProductImageId id)
    {
        var image = _variantImages.Find(item => item.Id == id);
        if (image is null) return false;
        _variantImages.Remove(image);
        Touch();
        return true;
    }

    internal void SetActive(bool isActive)
    {
        IsActive = isActive;
        Touch();
    }

    private static ProductPrice? ValidatePriceOverride(ProductPrice? price) =>
        price is { } value ? ProductPrice.From(value.Value) : null;

    private void Touch() => UpdatedAt = DateTime.UtcNow;
}
