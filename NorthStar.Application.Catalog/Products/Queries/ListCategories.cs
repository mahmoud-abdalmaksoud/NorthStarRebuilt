using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListCategories : IQuery<IReadOnlyList<CategoryLookupDto>>;
public sealed class ListCategoriesValidator : AbstractValidator<ListCategories>;

public sealed class ListCategoriesHandler(IProductReadRepository reader) : IRequestHandler<ListCategories, Result<IReadOnlyList<CategoryLookupDto>>>
{
    public async Task<Result<IReadOnlyList<CategoryLookupDto>>> Handle(ListCategories request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<CategoryLookupDto>>.Success(await reader.ListCategoriesAsync(cancellationToken));
}
