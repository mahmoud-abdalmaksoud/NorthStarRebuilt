using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListDeletedProductReviews(Guid ProductId, int Page = 1, int PageSize = 20) : ProductReviewsQuery(ProductId, Page, PageSize);
public sealed class ListDeletedProductReviewsValidator : ProductReviewsQueryValidator<ListDeletedProductReviews>;

public sealed class ListDeletedProductReviewsHandler(IProductReadRepository reader) : IRequestHandler<ListDeletedProductReviews, Result<ProductReviewsDto>>
{
    public async Task<Result<ProductReviewsDto>> Handle(ListDeletedProductReviews request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetReviewsAsync(request.ProductId, request.Page, request.PageSize,
            ProductReadScope.Deleted, cancellationToken));
}
