using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RemoveVariant(Guid ProductId, string ExpectedVersion, Guid VariantId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RemoveVariantValidator : ProductCommandValidator<RemoveVariant>
{
    public RemoveVariantValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
    }
}

public sealed class RemoveVariantHandler(
    ProductCommandExecutor executor,
    IPublisher publisher,
    ILogger<RemoveVariantHandler>? logger = null) : IRequestHandler<RemoveVariant, Result<ProductMutationResult>>
{
    private readonly ILogger<RemoveVariantHandler> _logger = logger ?? NullLogger<RemoveVariantHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(RemoveVariant request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            return product.RemoveVariant(ProductVariantId.From(request.VariantId))
                ? CommandResult.Ok(request.VariantId) : CommandResult.Missing("Variant");
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product variant removed. ProductId={ProductId}, ProductVariantId={ProductVariantId}",
                request.ProductId, request.VariantId);
            await publisher.Publish(new ProductVariantRemovedIntegrationEvent(request.ProductId, request.VariantId, DateTime.UtcNow), cancellationToken);
        }
        else
        {
            _logger.LogWarning("Remove product variant failed. ProductId={ProductId}, ProductVariantId={ProductVariantId}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.VariantId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
