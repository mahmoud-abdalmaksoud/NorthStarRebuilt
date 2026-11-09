using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record CreateProduct(string Name, string? Description, string SKU, decimal BasePrice,
    decimal? DiscountPrice = null, bool IsFeatured = false, Guid? BrandId = null, Guid? CategoryId = null)
    : ICommand<ProductMutationResult>;

public sealed class CreateProductValidator : AbstractValidator<CreateProduct>
{
    public CreateProductValidator()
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

public sealed class CreateProductHandler(ProductCommandExecutor executor, SkuAvailability skus, CatalogAssignments assignments)
    : IRequestHandler<CreateProduct, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(CreateProduct request, CancellationToken cancellationToken) =>
        executor.CreateAsync(async token =>
        {
            var sku = ProductSku.From(request.SKU);
            var error = await skus.ProductAsync(null, sku, token);
            if (error is not null) return Result<Product>.Failure(error);
            var selection = await assignments.ResolveAsync(null, request.BrandId, request.CategoryId, token);
            if (!selection.IsSuccess) return Result<Product>.Failure(selection.Errors);

            var product = Product.Create(ProductId.New(), ProductName.From(request.Name),
                ProductDescription.From(request.Description), ProductPrice.From(request.BasePrice), sku);
            if (request.DiscountPrice is { } price) product.SetDiscountPrice(ProductPrice.From(price));
            if (request.IsFeatured) product.SetFeatured(true);
            if (selection.Value.Brand is not null) product.AssignBrand(selection.Value.Brand);
            if (selection.Value.Category is not null) product.AssignCategory(selection.Value.Category);
            return Result<Product>.Success(product);
        }, cancellationToken);
}
