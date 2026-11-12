using NorthStar.Application.Catalog.Products.Queries;

namespace NorthStar.Application.Catalog.Abstractions;

public interface IProductReadRepository
{
    Task<PagedResult<ProductSummaryDto>> ListAsync(ProductSearch search, ProductReadScope scope, bool? isActive,
        CancellationToken cancellationToken);
    Task<ProductDetailsDto?> GetAsync(Guid id, ProductReadScope scope, CancellationToken cancellationToken);
    Task<ProductReviewsDto?> GetReviewsAsync(Guid productId, int page, int pageSize, ProductReadScope scope,
        CancellationToken cancellationToken);
    Task<IReadOnlyList<BrandLookupDto>> ListBrandsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<CategoryLookupDto>> ListCategoriesAsync(CancellationToken cancellationToken);
}
