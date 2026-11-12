using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListDeletedProducts(ProductSearch Search) : ProductListQuery(Search);
public sealed class ListDeletedProductsValidator : ProductListQueryValidator<ListDeletedProducts>;

public sealed class ListDeletedProductsHandler(IProductReadRepository reader) : IRequestHandler<ListDeletedProducts, Result<PagedResult<ProductSummaryDto>>>
{
    public async Task<Result<PagedResult<ProductSummaryDto>>> Handle(ListDeletedProducts request, CancellationToken cancellationToken) =>
        Result<PagedResult<ProductSummaryDto>>.Success(
            await reader.ListAsync(request.Search, ProductReadScope.Deleted, null, cancellationToken));
}
