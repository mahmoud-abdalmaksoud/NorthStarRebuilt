using FluentValidation;
using MediatR;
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

public sealed class ReduceVariantStockHandler(ProductCommandExecutor executor) : IRequestHandler<ReduceVariantStock, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(ReduceVariantStock request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            if (request.Quantity > variant.StockQuantity.Value)
                return Result<Guid?>.Failure(Error.Conflict("catalog.insufficient_stock", "The variant has insufficient stock."));
            product.ReduceVariantStock(variant.Id, request.Quantity);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);
}
