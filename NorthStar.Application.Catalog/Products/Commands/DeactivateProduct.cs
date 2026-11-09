using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record DeactivateProduct(Guid ProductId, string ExpectedVersion) : ProductCommand(ProductId, ExpectedVersion);

public sealed class DeactivateProductValidator : ProductCommandValidator<DeactivateProduct>
{
    public DeactivateProductValidator()
    {

    }
}

public sealed class DeactivateProductHandler(ProductCommandExecutor executor) : IRequestHandler<DeactivateProduct, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(DeactivateProduct request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.Deactivate();
            return CommandResult.Ok();
        }, cancellationToken);
}
