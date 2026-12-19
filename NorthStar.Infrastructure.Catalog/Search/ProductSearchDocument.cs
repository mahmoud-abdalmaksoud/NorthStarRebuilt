using System.Text.Json.Serialization;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Infrastructure.Catalog.Search;

internal sealed class ProductSearchDocument
{
    public Guid Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string SKU { get; set; } = string.Empty;
    public decimal BasePrice { get; set; }
    public decimal? DiscountPrice { get; set; }
    public decimal EffectivePrice { get; set; }
    public bool IsActive { get; set; }
    public bool IsFeatured { get; set; }
    public decimal AverageRating { get; set; }
    public string Version { get; set; } = string.Empty;
    public Guid? BrandId { get; set; }
    public string? BrandName { get; set; }
    public Guid? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public string? ParentCategoryName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? DeletedAt { get; set; }
    public string? MainImageUrl { get; set; }
    public bool IsInStock { get; set; }
    public IReadOnlyList<string> Sizes { get; set; } = [];
    public IReadOnlyList<string> Colors { get; set; } = [];

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float[]? Embedding { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmbeddingModel { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EmbeddingContentHash { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? EmbeddedAt { get; set; }

    public static ProductSearchDocument FromSource(ProductIndexDocument source) => new()
    {
        Id = source.Id,
        Name = source.Name,
        Description = source.Description,
        SKU = source.SKU,
        BasePrice = source.BasePrice,
        DiscountPrice = source.DiscountPrice,
        EffectivePrice = source.DiscountPrice ?? source.BasePrice,
        IsActive = source.IsActive,
        IsFeatured = source.IsFeatured,
        AverageRating = source.AverageRating,
        Version = source.Version,
        BrandId = source.BrandId,
        BrandName = source.BrandName,
        CategoryId = source.CategoryId,
        CategoryName = source.CategoryName,
        ParentCategoryName = source.ParentCategoryName,
        CreatedAt = DateTime.SpecifyKind(source.CreatedAt, DateTimeKind.Utc),
        DeletedAt = source.DeletedAt.HasValue ? DateTime.SpecifyKind(source.DeletedAt.Value, DateTimeKind.Utc) : null,
        MainImageUrl = source.MainImageUrl,
        IsInStock = source.IsInStock,
        Sizes = source.Sizes,
        Colors = source.Colors
    };

    public ProductSummaryDto ToSummaryDto() => new(
        Id,
        Name,
        SKU,
        BasePrice,
        DiscountPrice,
        IsActive,
        IsFeatured,
        AverageRating,
        Version,
        BrandId,
        BrandName,
        CategoryId,
        CategoryName,
        DateTime.SpecifyKind(CreatedAt, DateTimeKind.Utc),
        DeletedAt.HasValue ? DateTime.SpecifyKind(DeletedAt.Value, DateTimeKind.Utc) : null,
        MainImageUrl,
        IsInStock);

    public ProductSuggestionDto ToSuggestionDto() => new(
        Id,
        Name,
        SKU,
        BasePrice,
        DiscountPrice,
        BrandName,
        CategoryName,
        MainImageUrl);
}
