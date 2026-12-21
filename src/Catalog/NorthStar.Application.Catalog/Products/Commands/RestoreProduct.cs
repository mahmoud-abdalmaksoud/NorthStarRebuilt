using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class RestoreProductHandler(
    ProductCommandExecutor executor,
    ILogger<RestoreProductHandler>? logger = null) : IRequestHandler<RestoreProduct, Result<ProductMutationResult>>
{
    private readonly ILogger<RestoreProductHandler> _logger = logger ?? NullLogger<RestoreProductHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(RestoreProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.IsDeleted) return Result<Guid?>.Failure(Error.Conflict("catalog.not_deleted", "The product is not deleted."));
            product.Restore();
            return CommandResult.Ok();
        }, cancellationToken, includeDeleted: true, invalidationReason: "ProductRestored");

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product restored. ProductId={ProductId}", request.ProductId);
        }
        else
        {
            _logger.LogWarning("Product restore failed. ProductId={ProductId}, ErrorCodes={ErrorCodes}",
                request.ProductId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
