using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListProductReviews(Guid ProductId, int Page = 1, int PageSize = 20) : ProductReviewsQuery(ProductId, Page, PageSize);
public sealed class ListProductReviewsValidator : ProductReviewsQueryValidator<ListProductReviews>;

public sealed class ListProductReviewsHandler(IProductReadRepository reader) : IRequestHandler<ListProductReviews, Result<ProductReviewsDto>>
{
    public async Task<Result<ProductReviewsDto>> Handle(ListProductReviews request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetReviewsAsync(request.ProductId, request.Page, request.PageSize,
            ProductReadScope.Browse, cancellationToken));
}
