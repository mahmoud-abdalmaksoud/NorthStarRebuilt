using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

/// <summary>
/// Aggregate root for product details, variants, images, and reviews.
/// </summary>
public sealed class Product : Entity<ProductId>
{
    private readonly List<ProductVariant> _variants = [];
    private readonly List<ProductImage> _images = [];
    private readonly List<ProductReview> _reviews = [];

    private Product()
    {
    }

    private Product(ProductId id, ProductName name, ProductDescription description,
        ProductPrice basePrice, ProductSku sku)
        : base(ProductId.From(id.Value))
    {
        // Revalidate structs so default(T) cannot bypass value-object factories.
        Name = ProductName.From(name.Value);
        Description = ProductDescription.From(description.Value);
        BasePrice = ProductPrice.From(basePrice.Value);
        SKU = ProductSku.From(sku.Value);
        IsActive = true;
    }

    public ProductName Name { get; private set; }
    public ProductDescription Description { get; private set; }
    public ProductPrice BasePrice { get; private set; }
    public ProductPrice? DiscountPrice { get; private set; }
    public ProductSku SKU { get; private set; }
    public bool IsFeatured { get; private set; }
    public bool IsActive { get; private set; }
    public bool IsDeleted { get; private set; }
    public DateTime? DeletedAt { get; private set; }
    public string? DeletedBy { get; private set; }
    public Category? Category { get; private set; }
    public Brand? Brand { get; private set; }
    public ProductAverageRating AverageRating { get; private set; } = ProductAverageRating.Zero;

    public IReadOnlyCollection<ProductVariant> Variants => _variants.AsReadOnly();
    public IReadOnlyCollection<ProductImage> Images => _images.AsReadOnly();
    public IReadOnlyCollection<ProductReview> Reviews => _reviews.AsReadOnly();

    public static Product Create(ProductId id, ProductName name, ProductDescription description,
        ProductPrice basePrice, ProductSku sku) => new(id, name, description, basePrice, sku);

    public void ChangeName(ProductName name)
    {
        EnsureNotDeleted();
        Name = ProductName.From(name.Value);
        Touch();
    }

    public void ChangeDescription(ProductDescription description)
    {
        EnsureNotDeleted();
        Description = ProductDescription.From(description.Value);
        Touch();
    }

    public void ChangeBasePrice(ProductPrice basePrice)
    {
        EnsureNotDeleted();
        var validatedPrice = ProductPrice.From(basePrice.Value);
        if (DiscountPrice is { } discount && discount.Value > validatedPrice.Value)
        {
            throw new InvalidOperationException("The discount price cannot exceed the base price.");
        }

        BasePrice = validatedPrice;
        Touch();
    }

    public void ChangeSku(ProductSku sku)
    {
        EnsureNotDeleted();
        var validatedSku = ProductSku.From(sku.Value);
        if (_variants.Any(variant => variant.VariantSKU.Value == validatedSku.Value))
        {
            throw new InvalidOperationException("The product SKU must differ from its variant SKUs.");
        }

        SKU = validatedSku;
        Touch();
    }

    public void SetDiscountPrice(ProductPrice? discountPrice)
    {
        EnsureNotDeleted();
        ProductPrice? validatedPrice = discountPrice is { } price ? ProductPrice.From(price.Value) : null;
        if (validatedPrice is { } discount && discount.Value > BasePrice.Value)
        {
            throw new ArgumentOutOfRangeException(nameof(discountPrice),
                "The discount price must be between zero and the base price.");
        }

        DiscountPrice = validatedPrice;
        Touch();
    }

    public void Activate()
    {
        EnsureNotDeleted();
        IsActive = true;
        Touch();
    }

    public void Deactivate()
    {
        EnsureNotDeleted();
        IsActive = false;
        Touch();
    }

    public void SetFeatured(bool isFeatured)
    {
        EnsureNotDeleted();
        IsFeatured = isFeatured;
        Touch();
    }

    public void SoftDelete()
    {
        if (IsDeleted) throw new InvalidOperationException("The product is already deleted.");
        IsDeleted = true;
        IsActive = false;
        DeletedAt = DateTime.UtcNow;
        DeletedBy = null;
        Touch();
    }

    public void Restore()
    {
        if (!IsDeleted) throw new InvalidOperationException("The product is not deleted.");
        IsDeleted = false;
        IsActive = false;
        DeletedAt = null;
        DeletedBy = null;
        Touch();
    }

    public void AssignCategory(Category? category)
    {
        EnsureNotDeleted();
        Category = category;
        Touch();
    }

    public void AssignBrand(Brand? brand)
    {
        EnsureNotDeleted();
        Brand = brand;
        Touch();
    }

    public void AddVariant(ProductVariant variant)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(variant);
        EnsureBelongsToProduct(variant.ProductId);
        if (_variants.Any(existing => existing.Id == variant.Id))
        {
            throw new InvalidOperationException("A variant with this id already exists in the product.");
        }

        EnsureVariantSkuAvailable(variant.VariantSKU);
        if (variant.VariantImages.Any(image => !_images.Any(existing => ReferenceEquals(existing, image))))
        {
            throw new InvalidOperationException("Variant images must already belong to the product image collection.");
        }
        _variants.Add(variant);
        Touch();
    }

    public void ChangeVariantDetails(ProductVariantId id, ProductVariantSize size, ProductVariantColor color,
        ProductVariantSku variantSku, ProductPrice? priceOverride = null)
    {
        EnsureNotDeleted();
        var variant = FindVariant(id);
        EnsureVariantSkuAvailable(variantSku, id);
        variant.ChangeDetails(size, color, variantSku, priceOverride);
        Touch();
    }

    public void RestockVariant(ProductVariantId id, int quantity)
    {
        EnsureNotDeleted();
        FindVariant(id).Restock(quantity);
        Touch();
    }

    public void ReduceVariantStock(ProductVariantId id, int quantity)
    {
        EnsureNotDeleted();
        FindVariant(id).ReduceStock(quantity);
        Touch();
    }

    public void AddVariantImage(ProductVariantId id, ProductImageId imageId)
    {
        EnsureNotDeleted();
        var variant = FindVariant(id);
        var image = FindImage(imageId);
        variant.AddImage(image);
        Touch();
    }

    public bool RemoveVariantImage(ProductVariantId id, ProductImageId imageId)
    {
        EnsureNotDeleted();
        ProductImageId.From(imageId.Value);
        var removed = FindVariant(id).RemoveImage(imageId);
        if (removed) Touch();
        return removed;
    }

    public void SetVariantActive(ProductVariantId id, bool isActive)
    {
        EnsureNotDeleted();
        FindVariant(id).SetActive(isActive);
        Touch();
    }

    public bool RemoveVariant(ProductVariant variant)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(variant);
        EnsureBelongsToProduct(variant.ProductId);
        return RemoveVariant(variant.Id);
    }

    public bool RemoveVariant(ProductVariantId id)
    {
        EnsureNotDeleted();
        ProductVariantId.From(id.Value);
        var variant = _variants.Find(item => item.Id == id);
        if (variant is null) return false;
        _variants.Remove(variant);
        Touch();
        return true;
    }

    public void AddImage(ProductImage image, bool makePrimary = false)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(image);
        EnsureBelongsToProduct(image.ProductId);
        if (_images.Any(existing => existing.Id == image.Id))
        {
            throw new InvalidOperationException("An image with this id already exists in the product.");
        }

        _images.Add(image);
        if (_images.Count == 1 || makePrimary)
        {
            SetPrimaryImage(image.Id);
        }
        else
        {
            // A removed image may be reattached; its old primary flag is not authoritative.
            image.SetPrimary(false);
        }

        Touch();
    }

    public void ChangeImageDetails(ProductImageId id, ProductImageUrl url, int sortOrder)
    {
        EnsureNotDeleted();
        FindImage(id).ChangeDetails(url, sortOrder);
        Touch();
    }

    public void SetPrimaryImage(ProductImageId id)
    {
        EnsureNotDeleted();
        var primary = FindImage(id);
        foreach (var image in _images)
        {
            image.SetPrimary(image == primary);
        }

        Touch();
    }

    public bool RemoveImage(ProductImage image)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(image);
        EnsureBelongsToProduct(image.ProductId);
        return RemoveImage(image.Id);
    }

    public bool RemoveImage(ProductImageId id)
    {
        EnsureNotDeleted();
        ProductImageId.From(id.Value);
        var image = _images.Find(item => item.Id == id);
        if (image is null) return false;

        _images.Remove(image);
        foreach (var variant in _variants)
        {
            variant.RemoveImage(image.Id);
        }
        if (image.IsMain)
        {
            image.SetPrimary(false);
            var nextPrimary = _images.MinBy(item => item.SortOrder);
            if (nextPrimary is not null) nextPrimary.SetPrimary(true);
        }

        Touch();
        return true;
    }

    public void AddReview(ProductReview review)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(review);
        EnsureBelongsToProduct(review.ProductId);
        if (_reviews.Any(existing => existing.Id == review.Id))
        {
            throw new InvalidOperationException("A review with this id already exists in the product.");
        }

        _reviews.Add(review);
        RecalculateAverageRating();
        Touch();
    }

    public void ChangeReviewContent(ProductReviewId id, ProductReviewRating rating, ProductReviewComment comment)
    {
        EnsureNotDeleted();
        FindReview(id).ChangeContent(rating, comment);
        RecalculateAverageRating();
        Touch();
    }

    public bool RemoveReview(ProductReview review)
    {
        EnsureNotDeleted();
        ArgumentNullException.ThrowIfNull(review);
        EnsureBelongsToProduct(review.ProductId);
        return RemoveReview(review.Id);
    }

    public bool RemoveReview(ProductReviewId id)
    {
        EnsureNotDeleted();
        ProductReviewId.From(id.Value);
        var review = _reviews.Find(item => item.Id == id);
        if (review is null) return false;
        _reviews.Remove(review);
        RecalculateAverageRating();
        Touch();
        return true;
    }

    private ProductVariant FindVariant(ProductVariantId id)
    {
        ProductVariantId.From(id.Value);
        return _variants.Find(variant => variant.Id == id)
            ?? throw new KeyNotFoundException("The variant does not belong to this product.");
    }

    private ProductImage FindImage(ProductImageId id)
    {
        ProductImageId.From(id.Value);
        return _images.Find(image => image.Id == id)
            ?? throw new KeyNotFoundException("The image does not belong to this product.");
    }

    private ProductReview FindReview(ProductReviewId id)
    {
        ProductReviewId.From(id.Value);
        return _reviews.Find(review => review.Id == id)
            ?? throw new KeyNotFoundException("The review does not belong to this product.");
    }

    private void EnsureBelongsToProduct(ProductId productId)
    {
        if (productId != Id)
        {
            throw new InvalidOperationException("The entity belongs to a different product.");
        }
    }

    private void EnsureVariantSkuAvailable(ProductVariantSku sku, ProductVariantId? exceptId = null)
    {
        if (sku.Value == SKU.Value ||
            _variants.Any(variant => variant.Id != exceptId && variant.VariantSKU == sku))
        {
            throw new InvalidOperationException("Variant SKUs must be unique within the product and differ from the product SKU.");
        }
    }

    private void RecalculateAverageRating()
    {
        AverageRating = _reviews.Count == 0
            ? ProductAverageRating.Zero
            : ProductAverageRating.From(_reviews.Average(review => (decimal)review.RatingValue.Value));
    }
    private void EnsureNotDeleted()
    {
        if (IsDeleted) throw new InvalidOperationException("A deleted product must be restored before it can be changed.");
    }
}
