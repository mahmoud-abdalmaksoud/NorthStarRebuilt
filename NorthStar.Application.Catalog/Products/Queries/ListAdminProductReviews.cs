using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListAdminProductReviews(Guid ProductId, int Page = 1, int PageSize = 20) : ProductReviewsQuery(ProductId, Page, PageSize);
public sealed class ListAdminProductReviewsValidator : ProductReviewsQueryValidator<ListAdminProductReviews>;

public sealed class ListAdminProductReviewsHandler(IProductReadRepository reader) : IRequestHandler<ListAdminProductReviews, Result<ProductReviewsDto>>
{
    public async Task<Result<ProductReviewsDto>> Handle(ListAdminProductReviews request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetReviewsAsync(request.ProductId, request.Page, request.PageSize,
            ProductReadScope.Admin, cancellationToken));
}
