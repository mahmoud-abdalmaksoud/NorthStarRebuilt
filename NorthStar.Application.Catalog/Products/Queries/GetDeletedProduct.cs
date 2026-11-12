using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record GetDeletedProduct(Guid ProductId) : ProductDetailsQuery(ProductId);
public sealed class GetDeletedProductValidator : ProductDetailsQueryValidator<GetDeletedProduct>;

public sealed class GetDeletedProductHandler(IProductReadRepository reader) : IRequestHandler<GetDeletedProduct, Result<ProductDetailsDto>>
{
    public async Task<Result<ProductDetailsDto>> Handle(GetDeletedProduct request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetAsync(request.ProductId, ProductReadScope.Deleted, cancellationToken));
}
