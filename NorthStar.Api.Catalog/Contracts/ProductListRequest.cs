using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Api.Catalog.Contracts;

public class ProductListRequest
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? Search { get; init; }
    public Guid? BrandId { get; init; }
    public Guid? CategoryId { get; init; }
    public bool? IsFeatured { get; init; }
    public ProductSort Sort { get; init; } = ProductSort.CreatedAt;
    public bool Descending { get; init; } = true;

    public ProductSearch ToSearch() => new(Page, PageSize, Search, BrandId, CategoryId, IsFeatured, Sort, Descending);
}

public sealed class AdminProductListRequest : ProductListRequest
{
    public bool? IsActive { get; init; }
}
