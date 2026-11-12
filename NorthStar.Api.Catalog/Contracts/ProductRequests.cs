namespace NorthStar.Api.Catalog.Contracts;

public sealed class AddReviewRequest
{
    public required string UserId { get; init; }
    public required int Rating { get; init; }
    public string? Comment { get; init; }
}

public sealed class CreateProductRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string SKU { get; init; }
    public required decimal BasePrice { get; init; }
    public decimal? DiscountPrice { get; init; }
    public bool IsFeatured { get; init; }
    public Guid? BrandId { get; init; }
    public Guid? CategoryId { get; init; }
}

public sealed class UpdateProductRequest
{
    public required string Name { get; init; }
    public string? Description { get; init; }
    public required string SKU { get; init; }
    public required decimal BasePrice { get; init; }
    public decimal? DiscountPrice { get; init; }
    public required bool IsFeatured { get; init; }
    public Guid? BrandId { get; init; }
    public Guid? CategoryId { get; init; }
}

public sealed class StatusRequest
{
    public required bool IsActive { get; init; }
}

public sealed class AddVariantRequest
{
    public required string Size { get; init; }
    public required string Color { get; init; }
    public required string VariantSKU { get; init; }
    public int StockQuantity { get; init; }
    public decimal? PriceOverride { get; init; }
}

public sealed class UpdateVariantRequest
{
    public required string Size { get; init; }
    public required string Color { get; init; }
    public required string VariantSKU { get; init; }
    public decimal? PriceOverride { get; init; }
}

public sealed class StockRequest
{
    public required int Quantity { get; init; }
}

public sealed class AddImageRequest
{
    public required string ImageUrl { get; init; }
    public int SortOrder { get; init; }
    public bool MakePrimary { get; init; }
}

public sealed class UpdateImageRequest
{
    public required string ImageUrl { get; init; }
    public required int SortOrder { get; init; }
}
