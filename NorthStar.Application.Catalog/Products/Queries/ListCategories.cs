using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListCategories : IQuery<IReadOnlyList<CategoryLookupDto>>, ICacheableQuery
{
    public string CacheModule => CatalogCacheConventions.ModuleName;
    public string CacheOperation => nameof(ListCategories);
    public string CachePolicy => CatalogCacheConventions.Policies.Categories;
    public string CacheKey => CatalogCacheConventions.Keys.Categories;
    public IReadOnlyCollection<string> CacheTags => [CatalogCacheConventions.Tags.Categories];
}
public sealed class ListCategoriesValidator : AbstractValidator<ListCategories>;

public sealed class ListCategoriesHandler(IProductReadRepository reader) : IRequestHandler<ListCategories, Result<IReadOnlyList<CategoryLookupDto>>>
{
    public async Task<Result<IReadOnlyList<CategoryLookupDto>>> Handle(ListCategories request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<CategoryLookupDto>>.Success(await reader.ListCategoriesAsync(cancellationToken));
}
