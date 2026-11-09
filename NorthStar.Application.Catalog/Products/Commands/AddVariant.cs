using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record AddVariant(Guid ProductId, string ExpectedVersion, string Size, string Color,
    string VariantSKU, int StockQuantity = 0, decimal? PriceOverride = null) : ProductCommand(ProductId, ExpectedVersion);

public sealed class AddVariantValidator : ProductCommandValidator<AddVariant>
{
    public AddVariantValidator()
    {
        RuleFor(command => command.Size).Must(ProductInput.Size).WithMessage("A valid size is required.");
        RuleFor(command => command.Color).Must(ProductInput.Color).WithMessage("A valid color is required.");
        RuleFor(command => command.VariantSKU).Must(ProductInput.Sku).WithMessage("A valid variant SKU is required.");
        RuleFor(command => command.StockQuantity).GreaterThanOrEqualTo(0);
        RuleFor(command => command.PriceOverride).Must(price => price is null || price >= 0 && price <= ProductInput.MaximumPrice);
    }
}

public sealed class AddVariantHandler(ProductCommandExecutor executor, SkuAvailability skus)
    : IRequestHandler<AddVariant, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(AddVariant request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, async (product, token) =>
        {
            var sku = ProductVariantSku.From(request.VariantSKU);
            var error = await skus.VariantAsync(product, sku, null, token);
            if (error is not null) return Result<Guid?>.Failure(error);
            var variant = ProductVariant.Create(ProductVariantId.New(), product.Id,
                ProductVariantSize.From(request.Size), ProductVariantColor.From(request.Color), sku,
                ProductVariantStockQuantity.From(request.StockQuantity),
                request.PriceOverride is { } price ? ProductPrice.From(price) : null);
            product.AddVariant(variant);
            return CommandResult.Ok(variant.Id.Value);
        }, cancellationToken);
}
