using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class BrowseProductsHandler(
    IProductReadRepository reader,
    IProductSearchService? searchService = null,
    ILogger<BrowseProductsHandler>? logger = null) : IRequestHandler<BrowseProducts, Result<PagedResult<ProductSummaryDto>>>
{
    private readonly ILogger<BrowseProductsHandler> _logger = logger ?? NullLogger<BrowseProductsHandler>.Instance;

    public async Task<Result<PagedResult<ProductSummaryDto>>> Handle(BrowseProducts request, CancellationToken cancellationToken)
    {
        if (searchService is { IsEnabled: true })
        {
            try
            {
                var indexed = await searchService.SearchAsync(request.Search, cancellationToken);
                if (indexed is not null)
                    return Result<PagedResult<ProductSummaryDto>>.Success(indexed);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Elasticsearch product search failed; falling back to SQL Server.");
            }
        }

        return Result<PagedResult<ProductSummaryDto>>.Success(
            await reader.ListAsync(request.Search, ProductReadScope.Browse, null, cancellationToken));
    }
}
