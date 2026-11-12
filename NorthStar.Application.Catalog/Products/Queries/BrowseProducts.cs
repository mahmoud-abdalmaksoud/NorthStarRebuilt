using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record BrowseProducts(ProductSearch Search) : ProductListQuery(Search);
public sealed class BrowseProductsValidator : ProductListQueryValidator<BrowseProducts>;

public sealed class BrowseProductsHandler(IProductReadRepository reader) : IRequestHandler<BrowseProducts, Result<PagedResult<ProductSummaryDto>>>
{
    public async Task<Result<PagedResult<ProductSummaryDto>>> Handle(BrowseProducts request, CancellationToken cancellationToken) =>
        Result<PagedResult<ProductSummaryDto>>.Success(
            await reader.ListAsync(request.Search, ProductReadScope.Browse, null, cancellationToken));
}
