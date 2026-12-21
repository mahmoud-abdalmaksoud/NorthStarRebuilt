using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record GetAdminProduct(Guid ProductId) : ProductDetailsQuery(ProductId);
public sealed class GetAdminProductValidator : ProductDetailsQueryValidator<GetAdminProduct>;

public sealed class GetAdminProductHandler(IProductReadRepository reader) : IRequestHandler<GetAdminProduct, Result<ProductDetailsDto>>
{
    public async Task<Result<ProductDetailsDto>> Handle(GetAdminProduct request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetAsync(request.ProductId, ProductReadScope.Admin, cancellationToken));
}
