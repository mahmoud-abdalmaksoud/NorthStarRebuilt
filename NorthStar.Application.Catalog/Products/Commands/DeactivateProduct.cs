using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class DeactivateProductHandler(
    ProductCommandExecutor executor,
    IPublisher publisher,
    ILogger<DeactivateProductHandler>? logger = null) : IRequestHandler<DeactivateProduct, Result<ProductMutationResult>>
{
    private readonly ILogger<DeactivateProductHandler> _logger = logger ?? NullLogger<DeactivateProductHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(DeactivateProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.Deactivate();
            return CommandResult.Ok();
        }, cancellationToken, invalidationReason: "ProductDeactivated");

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product deactivated. ProductId={ProductId}", request.ProductId);
            await publisher.Publish(new ProductDeactivatedIntegrationEvent(request.ProductId, DateTime.UtcNow), cancellationToken);
        }
        else
        {
            _logger.LogWarning("Product deactivation failed. ProductId={ProductId}, ErrorCodes={ErrorCodes}",
                request.ProductId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
