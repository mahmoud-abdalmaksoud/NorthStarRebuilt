using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record ReduceVariantStock(Guid ProductId, string ExpectedVersion, Guid VariantId, int Quantity) : ProductCommand(ProductId, ExpectedVersion);

public sealed class ReduceVariantStockValidator : ProductCommandValidator<ReduceVariantStock>
{
    public ReduceVariantStockValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Quantity).GreaterThan(0);
    }
}

public sealed class ReduceVariantStockHandler(
    ProductCommandExecutor executor,
    ILogger<ReduceVariantStockHandler>? logger = null) : IRequestHandler<ReduceVariantStock, Result<ProductMutationResult>>
{
    private readonly ILogger<ReduceVariantStockHandler> _logger = logger ?? NullLogger<ReduceVariantStockHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(ReduceVariantStock request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            if (request.Quantity > variant.StockQuantity.Value)
                return Result<Guid?>.Failure(Error.Conflict("catalog.insufficient_stock", "The variant has insufficient stock."));
            product.ReduceVariantStock(variant.Id, request.Quantity);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product variant stock reduced. ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}",
                request.ProductId, request.VariantId, request.Quantity);
        }
        else
        {
            _logger.LogWarning("Product variant stock reduction failed. ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.VariantId, request.Quantity, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
