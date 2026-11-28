using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record SoftDeleteProduct(Guid ProductId, string ExpectedVersion) : ProductCommand(ProductId, ExpectedVersion);

public sealed class SoftDeleteProductValidator : ProductCommandValidator<SoftDeleteProduct>
{
    public SoftDeleteProductValidator()
    {

    }
}

public sealed class SoftDeleteProductHandler(ProductCommandExecutor executor, IPublisher publisher) : IRequestHandler<SoftDeleteProduct, Result<ProductMutationResult>>
{
    public async Task<Result<ProductMutationResult>> Handle(SoftDeleteProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.SoftDelete();
            return CommandResult.Ok();
        }, cancellationToken);

        if (result.IsSuccess)
            await publisher.Publish(new ProductSoftDeletedIntegrationEvent(request.ProductId, DateTime.UtcNow), cancellationToken);

        return result;
    }
}
