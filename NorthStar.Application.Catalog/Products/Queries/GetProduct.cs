using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record GetProduct(Guid ProductId) : ProductDetailsQuery(ProductId);
public sealed class GetProductValidator : ProductDetailsQueryValidator<GetProduct>;

public sealed class GetProductHandler(IProductReadRepository reader) : IRequestHandler<GetProduct, Result<ProductDetailsDto>>
{
    public async Task<Result<ProductDetailsDto>> Handle(GetProduct request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetAsync(request.ProductId, ProductReadScope.Browse, cancellationToken));
}
