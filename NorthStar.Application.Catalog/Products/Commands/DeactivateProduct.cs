using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Contracts;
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

public sealed class DeactivateProductHandler(ProductCommandExecutor executor, IPublisher publisher) : IRequestHandler<DeactivateProduct, Result<ProductMutationResult>>
{
    public async Task<Result<ProductMutationResult>> Handle(DeactivateProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.Deactivate();
            return CommandResult.Ok();
        }, cancellationToken);

        if (result.IsSuccess)
            await publisher.Publish(new ProductDeactivatedIntegrationEvent(request.ProductId, DateTime.UtcNow), cancellationToken);

        return result;
    }
}
