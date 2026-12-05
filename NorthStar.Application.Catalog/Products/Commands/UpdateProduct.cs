using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record UpdateProduct(Guid ProductId, string ExpectedVersion, string Name, string? Description, string SKU,
    decimal BasePrice, decimal? DiscountPrice, bool IsFeatured, Guid? BrandId, Guid? CategoryId)
    : ProductCommand(ProductId, ExpectedVersion);

public sealed class UpdateProductValidator : ProductCommandValidator<UpdateProduct>
{
    public UpdateProductValidator()
    {
        RuleFor(command => command.Name).Must(ProductInput.Name).WithMessage("A valid product name is required.");
        RuleFor(command => command.Description).Must(ProductInput.Description).WithMessage("The product description is too long.");
        RuleFor(command => command.SKU).Must(ProductInput.Sku).WithMessage("A valid SKU is required.");
        RuleFor(command => command.BasePrice).InclusiveBetween(0, ProductInput.MaximumPrice);
        RuleFor(command => command.DiscountPrice).Must((command, price) => price is null || price >= 0 && price <= command.BasePrice)
            .WithMessage("DiscountPrice must be between zero and BasePrice.");
        RuleFor(command => command.BrandId).Must(id => id is null || id != Guid.Empty);
        RuleFor(command => command.CategoryId).Must(id => id is null || id != Guid.Empty);
    }
}

public sealed class UpdateProductHandler(
    ProductCommandExecutor executor,
    SkuAvailability skus,
    CatalogAssignments assignments,
    ILogger<UpdateProductHandler>? logger = null)
    : IRequestHandler<UpdateProduct, Result<ProductMutationResult>>
{
    private readonly ILogger<UpdateProductHandler> _logger = logger ?? NullLogger<UpdateProductHandler>.Instance;

    public async Task<Result<ProductMutationResult>> Handle(UpdateProduct request, CancellationToken cancellationToken)
    {
        var result = await executor.ApplyAsync(request.ProductId, request.ExpectedVersion, async (product, token) =>
        {
            var sku = ProductSku.From(request.SKU);
            var error = await skus.ProductAsync(product, sku, token);
            if (error is not null) return Result<Guid?>.Failure(error);
            var selection = await assignments.ResolveAsync(product, request.BrandId, request.CategoryId, token);
            if (!selection.IsSuccess) return Result<Guid?>.Failure(selection.Errors);

            product.ChangeName(ProductName.From(request.Name));
            product.ChangeDescription(ProductDescription.From(request.Description));
            product.ChangeSku(sku);
            // Apply a valid final price pair even when the old discount exceeds the new base.
            product.SetDiscountPrice(null);
            product.ChangeBasePrice(ProductPrice.From(request.BasePrice));
            product.SetDiscountPrice(request.DiscountPrice is { } price ? ProductPrice.From(price) : null);
            product.SetFeatured(request.IsFeatured);
            product.AssignBrand(selection.Value.Brand);
            product.AssignCategory(selection.Value.Category);
            return CommandResult.Ok();
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Product updated. ProductId={ProductId}, Sku={Sku}, BasePrice={BasePrice}, DiscountPrice={DiscountPrice}, IsFeatured={IsFeatured}",
                request.ProductId, request.SKU, request.BasePrice, request.DiscountPrice, request.IsFeatured);
        }
        else
        {
            _logger.LogWarning("Product update failed. ProductId={ProductId}, Sku={Sku}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.SKU, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
