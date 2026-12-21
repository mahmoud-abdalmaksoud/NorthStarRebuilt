using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListBrands : IQuery<IReadOnlyList<BrandLookupDto>>, ICacheableQuery
{
    public string CacheModule => CatalogCacheConventions.ModuleName;
    public string CacheOperation => nameof(ListBrands);
    public string CachePolicy => CatalogCacheConventions.Policies.Brands;
    public string CacheKey => CatalogCacheConventions.Keys.Brands;
    public IReadOnlyCollection<string> CacheTags => [CatalogCacheConventions.Tags.Brands];
}
public sealed class ListBrandsValidator : AbstractValidator<ListBrands>;

public sealed class ListBrandsHandler(IProductReadRepository reader) : IRequestHandler<ListBrands, Result<IReadOnlyList<BrandLookupDto>>>
{
    public async Task<Result<IReadOnlyList<BrandLookupDto>>> Handle(ListBrands request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<BrandLookupDto>>.Success(await reader.ListBrandsAsync(cancellationToken));
}
