namespace NorthStar.Persistence.Catalog.ReadModel;

// Internal read-only scalar mappings share the existing tables; they are not domain entities.
internal sealed class ProductRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public string Description { get; set; } = null!;
    public string SKU { get; set; } = null!;
    public decimal BasePrice { get; set; }
    public decimal? DiscountPrice { get; set; }
    public decimal AverageRating { get; set; }
    public bool IsActive { get; set; }
    public bool IsFeatured { get; set; }
    public bool IsDeleted { get; set; }
    public Guid? BrandId { get; set; }
    public Guid? CategoryId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public byte[] RowVersion { get; set; } = null!;
}

internal sealed class VariantRow
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string Size { get; set; } = null!;
    public string Color { get; set; } = null!;
    public string VariantSKU { get; set; } = null!;
    public int StockQuantity { get; set; }
    public decimal? PriceOverride { get; set; }
    public bool IsActive { get; set; }
}

internal sealed class ImageRow
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string ImageUrl { get; set; } = null!;
    public int SortOrder { get; set; }
    public bool IsMain { get; set; }
}

internal sealed class ReviewRow
{
    public Guid Id { get; set; }
    public Guid ProductId { get; set; }
    public string UserId { get; set; } = null!;
    public int RatingValue { get; set; }
    public string Comment { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
}

internal sealed class VariantImageRow
{
    public Guid ProductId { get; set; }
    public Guid ProductVariantId { get; set; }
    public Guid ProductImageId { get; set; }
}

internal sealed class BrandRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public bool IsActive { get; set; }
}

internal sealed class CategoryRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = null!;
    public bool IsActive { get; set; }
    public Guid? ParentCategoryId { get; set; }
}
