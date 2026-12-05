using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RestockVariant(Guid ProductId, string ExpectedVersion, Guid VariantId, int Quantity) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RestockVariantValidator : ProductCommandValidator<RestockVariant>
{
    public RestockVariantValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Quantity).GreaterThan(0);
    }
}

public sealed class RestockVariantHandler(
    ProductCommandExecutor executor,
    ILogger<RestockVariantHandler>? logger = null) : IRequestHandler<RestockVariant, Result<ProductMutationResult>>
{
    private readonly ILogger<RestockVariantHandler> _logger = logger ?? NullLogger<RestockVariantHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(RestockVariant request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            if ((long)variant.StockQuantity.Value + request.Quantity > int.MaxValue)
                return Result<Guid?>.Failure(Error.Conflict("catalog.stock_overflow", "The resulting stock exceeds the supported quantity."));
            product.RestockVariant(variant.Id, request.Quantity);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product variant restocked. ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}",
                request.ProductId, request.VariantId, request.Quantity);
        }
        else
        {
            _logger.LogWarning("Product variant restock failed. ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.VariantId, request.Quantity, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
