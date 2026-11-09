using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RestoreProduct(Guid ProductId, string ExpectedVersion) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RestoreProductValidator : ProductCommandValidator<RestoreProduct>
{
    public RestoreProductValidator()
    {

    }
}

public sealed class RestoreProductHandler(ProductCommandExecutor executor) : IRequestHandler<RestoreProduct, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(RestoreProduct request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.IsDeleted) return Result<Guid?>.Failure(Error.Conflict("catalog.not_deleted", "The product is not deleted."));
            product.Restore();
            return CommandResult.Ok();
        }, cancellationToken, includeDeleted: true);
}
