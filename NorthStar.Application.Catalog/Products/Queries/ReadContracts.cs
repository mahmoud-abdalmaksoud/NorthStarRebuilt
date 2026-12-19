namespace NorthStar.Application.Catalog.Products.Queries;

public enum ProductSort { CreatedAt, Name, SKU, BasePrice, AverageRating }
public enum ProductReadScope { Browse, Admin, Deleted }

public sealed record ProductSearch(int Page = 1, int PageSize = 20, string? Search = null,
    Guid? BrandId = null, Guid? CategoryId = null, bool? IsFeatured = null,
    ProductSort Sort = ProductSort.CreatedAt, bool Descending = true,
    decimal? MinPrice = null, decimal? MaxPrice = null, bool? InStockOnly = null, string? Color = null);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public sealed record ProductSummaryDto(Guid Id, string Name, string SKU, decimal BasePrice, decimal? DiscountPrice,
    bool IsActive, bool IsFeatured, decimal AverageRating, string Version, Guid? BrandId, string? BrandName,
    Guid? CategoryId, string? CategoryName, DateTime CreatedAt, DateTime? DeletedAt,
    string? MainImageUrl = null, bool IsInStock = false);

public sealed record ProductImageDto(Guid Id, string ImageUrl, int SortOrder, bool IsMain);

public sealed record ProductVariantDto(Guid Id, string Size, string Color, string VariantSKU,
    int StockQuantity, decimal? PriceOverride, bool IsActive, IReadOnlyList<Guid> ImageIds);

public sealed record ProductDetailsDto(Guid Id, string Name, string Description, string SKU, decimal BasePrice,
    decimal? DiscountPrice, bool IsActive, bool IsFeatured, decimal AverageRating, int ReviewCount, string Version,
    Guid? BrandId, string? BrandName, Guid? CategoryId, string? CategoryName, DateTime CreatedAt,
    DateTime? UpdatedAt, DateTime? DeletedAt, IReadOnlyList<ProductImageDto> Images, IReadOnlyList<ProductVariantDto> Variants);

public sealed record ProductReviewDto(Guid Id, int Rating, string Comment, DateTime CreatedAt, string? UserId);
public sealed record ProductReviewsDto(Guid ProductId, string Version, PagedResult<ProductReviewDto> Reviews);
public sealed record BrandLookupDto(Guid Id, string Name);
public sealed record CategoryLookupDto(Guid Id, string Name, Guid? ParentCategoryId);
