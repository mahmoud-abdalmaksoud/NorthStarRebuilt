using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record SetVariantActive(Guid ProductId, string ExpectedVersion, Guid VariantId, bool IsActive) : ProductCommand(ProductId, ExpectedVersion);

public sealed class SetVariantActiveValidator : ProductCommandValidator<SetVariantActive>
{
    public SetVariantActiveValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
    }
}

public sealed class SetVariantActiveHandler(
    ProductCommandExecutor executor,
    ILogger<SetVariantActiveHandler>? logger = null) : IRequestHandler<SetVariantActive, Result<ProductMutationResult>>
{
    private readonly ILogger<SetVariantActiveHandler> _logger = logger ?? NullLogger<SetVariantActiveHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(SetVariantActive request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.Variants.Any(item => item.Id.Value == request.VariantId)) return CommandResult.Missing("Variant");
            product.SetVariantActive(ProductVariantId.From(request.VariantId), request.IsActive);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product variant active status updated. ProductId={ProductId}, ProductVariantId={ProductVariantId}, IsActive={IsActive}",
                request.ProductId, request.VariantId, request.IsActive);
        }
        else
        {
            _logger.LogWarning("Set product variant active status failed. ProductId={ProductId}, ProductVariantId={ProductVariantId}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.VariantId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
