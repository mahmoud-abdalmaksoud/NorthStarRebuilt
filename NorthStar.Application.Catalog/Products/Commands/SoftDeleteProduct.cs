using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class SoftDeleteProductHandler(
    ProductCommandExecutor executor,
    IPublisher publisher,
    ILogger<SoftDeleteProductHandler>? logger = null) : IRequestHandler<SoftDeleteProduct, Result<ProductMutationResult>>
{
    private readonly ILogger<SoftDeleteProductHandler> _logger = logger ?? NullLogger<SoftDeleteProductHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(SoftDeleteProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.SoftDelete();
            return CommandResult.Ok();
        }, cancellationToken, invalidationReason: "ProductSoftDeleted");

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product soft-deleted. ProductId={ProductId}", request.ProductId);
            await publisher.Publish(new ProductSoftDeletedIntegrationEvent(request.ProductId, DateTime.UtcNow), cancellationToken);
        }
        else
        {
            _logger.LogWarning("Product soft-delete failed. ProductId={ProductId}, ErrorCodes={ErrorCodes}",
                request.ProductId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
