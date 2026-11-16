using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListAdminProducts(ProductSearch Search, bool? IsActive = null) : ProductListQuery(Search);
public sealed class ListAdminProductsValidator : ProductListQueryValidator<ListAdminProducts>;

public sealed class ListAdminProductsHandler(IProductReadRepository reader) : IRequestHandler<ListAdminProducts, Result<PagedResult<ProductSummaryDto>>>
{
    public async Task<Result<PagedResult<ProductSummaryDto>>> Handle(ListAdminProducts request, CancellationToken cancellationToken)
    {

        return Result<PagedResult<ProductSummaryDto>>.Success(
            await reader.ListAsync(request.Search, ProductReadScope.Admin, request.IsActive, cancellationToken));
    }
}
