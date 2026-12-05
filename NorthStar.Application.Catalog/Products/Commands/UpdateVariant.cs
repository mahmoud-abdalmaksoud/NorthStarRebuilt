using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record UpdateVariant(Guid ProductId, string ExpectedVersion, Guid VariantId, string Size, string Color,
    string VariantSKU, decimal? PriceOverride = null) : ProductCommand(ProductId, ExpectedVersion);

public sealed class UpdateVariantValidator : ProductCommandValidator<UpdateVariant>
{
    public UpdateVariantValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.Size).Must(ProductInput.Size).WithMessage("A valid size is required.");
        RuleFor(command => command.Color).Must(ProductInput.Color).WithMessage("A valid color is required.");
        RuleFor(command => command.VariantSKU).Must(ProductInput.Sku).WithMessage("A valid variant SKU is required.");
        RuleFor(command => command.PriceOverride).Must(price => price is null || price >= 0 && price <= ProductInput.MaximumPrice);
    }
}

public sealed class UpdateVariantHandler(
    ProductCommandExecutor executor,
    SkuAvailability skus,
    ILogger<UpdateVariantHandler>? logger = null)
    : IRequestHandler<UpdateVariant, Result<ProductMutationResult>>
{
    private readonly ILogger<UpdateVariantHandler> _logger = logger ?? NullLogger<UpdateVariantHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(UpdateVariant request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, async (product, token) =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            var sku = ProductVariantSku.From(request.VariantSKU);
            var error = await skus.VariantAsync(product, sku, variant.Id, token);
            if (error is not null) return Result<Guid?>.Failure(error);
            product.ChangeVariantDetails(variant.Id, ProductVariantSize.From(request.Size),
                ProductVariantColor.From(request.Color), sku,
                request.PriceOverride is { } price ? ProductPrice.From(price) : null);
            return CommandResult.Ok(variant.Id.Value);
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Product variant updated. ProductId={ProductId}, ProductVariantId={ProductVariantId}, VariantSku={VariantSku}",
                request.ProductId, request.VariantId, request.VariantSKU);
        }
        else
        {
            _logger.LogWarning("Update product variant failed. ProductId={ProductId}, ProductVariantId={ProductVariantId}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.VariantId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
