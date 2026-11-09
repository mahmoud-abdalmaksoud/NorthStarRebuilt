using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record ActivateProduct(Guid ProductId, string ExpectedVersion) : ProductCommand(ProductId, ExpectedVersion);

public sealed class ActivateProductValidator : ProductCommandValidator<ActivateProduct>
{
    public ActivateProductValidator()
    {

    }
}

public sealed class ActivateProductHandler(ProductCommandExecutor executor) : IRequestHandler<ActivateProduct, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(ActivateProduct request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.Activate();
            return CommandResult.Ok();
        }, cancellationToken);
}
