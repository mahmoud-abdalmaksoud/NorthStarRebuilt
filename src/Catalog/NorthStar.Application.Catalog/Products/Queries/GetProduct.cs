using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record GetProduct(Guid ProductId) : ProductDetailsQuery(ProductId), ICacheableQuery
{
    public string CacheModule => CatalogCacheConventions.ModuleName;
    public string CacheOperation => nameof(GetProduct);
    public string CachePolicy => CatalogCacheConventions.Policies.ProductDetails;
    public string CacheKey => CatalogCacheConventions.Keys.ProductDetails(ProductId);
    public IReadOnlyCollection<string> CacheTags => CatalogCacheConventions.Tags.ForProductDetails(ProductId);
}
public sealed class GetProductValidator : ProductDetailsQueryValidator<GetProduct>;

public sealed class GetProductHandler(IProductReadRepository reader) : IRequestHandler<GetProduct, Result<ProductDetailsDto>>
{
    public async Task<Result<ProductDetailsDto>> Handle(GetProduct request, CancellationToken cancellationToken) =>
        QueryResult.Found(await reader.GetAsync(request.ProductId, ProductReadScope.Browse, cancellationToken));
}
