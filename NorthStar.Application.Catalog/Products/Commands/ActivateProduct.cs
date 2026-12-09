using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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

public sealed class ActivateProductHandler(
    ProductCommandExecutor executor,
    ILogger<ActivateProductHandler>? logger = null) : IRequestHandler<ActivateProduct, Result<ProductMutationResult>>
{
    private readonly ILogger<ActivateProductHandler> _logger = logger ?? NullLogger<ActivateProductHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(ActivateProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            product.Activate();
            return CommandResult.Ok();
        }, cancellationToken, invalidationReason: "ProductActivated");

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product activated. ProductId={ProductId}", request.ProductId);
        }
        else
        {
            _logger.LogWarning("Product activation failed. ProductId={ProductId}, ErrorCodes={ErrorCodes}",
                request.ProductId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
