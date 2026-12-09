using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record BrowseProducts(ProductSearch Search) : ProductListQuery(Search), ICacheableQuery
{
    public string CacheModule => CatalogCacheConventions.ModuleName;
    public string CacheOperation => nameof(BrowseProducts);
    public string CachePolicy => CatalogCacheConventions.Policies.ProductListing;
    public string CacheKey => CatalogCacheConventions.Keys.ProductListing(Search);
    public IReadOnlyCollection<string> CacheTags => CatalogCacheConventions.Tags.ForProductListing(Search);
    public bool BypassCache => Search.Page > CatalogCacheConventions.MaxCachedListingPage;
}
public sealed class BrowseProductsValidator : ProductListQueryValidator<BrowseProducts>;

public sealed class BrowseProductsHandler(IProductReadRepository reader) : IRequestHandler<BrowseProducts, Result<PagedResult<ProductSummaryDto>>>
{
    public async Task<Result<PagedResult<ProductSummaryDto>>> Handle(BrowseProducts request, CancellationToken cancellationToken) =>
        Result<PagedResult<ProductSummaryDto>>.Success(
            await reader.ListAsync(request.Search, ProductReadScope.Browse, null, cancellationToken));
}
