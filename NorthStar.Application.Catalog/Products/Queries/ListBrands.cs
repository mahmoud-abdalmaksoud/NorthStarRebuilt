using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Common;

namespace NorthStar.Application.Catalog.Products.Queries;

public sealed record ListBrands : IQuery<IReadOnlyList<BrandLookupDto>>;
public sealed class ListBrandsValidator : AbstractValidator<ListBrands>;

public sealed class ListBrandsHandler(IProductReadRepository reader) : IRequestHandler<ListBrands, Result<IReadOnlyList<BrandLookupDto>>>
{
    public async Task<Result<IReadOnlyList<BrandLookupDto>>> Handle(ListBrands request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<BrandLookupDto>>.Success(await reader.ListBrandsAsync(cancellationToken));
}
