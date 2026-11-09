using FluentValidation;
using MediatR;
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

public sealed class RestockVariantHandler(ProductCommandExecutor executor) : IRequestHandler<RestockVariant, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(RestockVariant request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            if ((long)variant.StockQuantity.Value + request.Quantity > int.MaxValue)
                return Result<Guid?>.Failure(Error.Conflict("catalog.stock_overflow", "The resulting stock exceeds the supported quantity."));
            product.RestockVariant(variant.Id, request.Quantity);
            return CommandResult.Ok(request.VariantId);
        }, cancellationToken);
}
