using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class ProductImage : Entity<ProductImageId>
{
    private ProductImage()
    {
    }

    private ProductImage(ProductImageId id, ProductId productId, ProductImageUrl imageUrl, int sortOrder)
        : base(ProductImageId.From(id.Value))
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sortOrder);
        ProductId = ProductId.From(productId.Value);
        ImageUrl = ProductImageUrl.From(imageUrl.Value);
        SortOrder = sortOrder;
    }

    public ProductId ProductId { get; private set; }
    public ProductImageUrl ImageUrl { get; private set; }
    public bool IsMain { get; private set; }
    public int SortOrder { get; private set; }

    public static ProductImage Create(ProductImageId id, ProductId productId,
        ProductImageUrl imageUrl, int sortOrder = 0) => new(id, productId, imageUrl, sortOrder);

    internal void ChangeDetails(ProductImageUrl imageUrl, int sortOrder)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sortOrder);
        var validatedUrl = ProductImageUrl.From(imageUrl.Value);
        ImageUrl = validatedUrl;
        SortOrder = sortOrder;
        Touch();
    }

    internal void SetPrimary(bool isPrimary)
    {
        if (IsMain == isPrimary) return;
        IsMain = isPrimary;
        Touch();
    }
}
