using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListProductReviews(Guid ProductId, int Page = 1, int PageSize = 20) : ProductReviewsQuery(ProductId, Page, PageSize), ICacheableQuery
{
    public string CacheModule => CatalogCacheConventions.ModuleName;
    public string CacheOperation => nameof(ListProductReviews);
    public string CachePolicy => CatalogCacheConventions.Policies.ProductReviews;
    public string CacheKey => CatalogCacheConventions.Keys.ProductReviews(ProductId, Page, PageSize);
    public IReadOnlyCollection<string> CacheTags => CatalogCacheConventions.Tags.ForProductReviews(ProductId);
    public bool BypassCache => Page > CatalogCacheConventions.MaxCachedReviewsPage;
}
public sealed class ListProductReviewsValidator : ProductReviewsQueryValidator<ListProductReviews>;

public sealed class ListProductReviewsHandler(IProductReadRepository reader) : IRequestHandler<ListProductReviews, Result<ProductReviewsDto>>
{
    public async Task<Result<ProductReviewsDto>> Handle(ListProductReviews request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetReviewsAsync(request.ProductId, request.Page, request.PageSize,
            ProductReadScope.Browse, cancellationToken));
}
