using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record AddProductImage(Guid ProductId, string ExpectedVersion, string ImageUrl, int SortOrder = 0, bool MakePrimary = false) : ProductCommand(ProductId, ExpectedVersion);

public sealed class AddProductImageValidator : ProductCommandValidator<AddProductImage>
{
    public AddProductImageValidator()
    {
        RuleFor(command => command.ImageUrl).Must(ProductInput.Url).WithMessage("A valid HTTP or HTTPS image URL is required.");
        RuleFor(command => command.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public sealed class AddProductImageHandler(ProductCommandExecutor executor) : IRequestHandler<AddProductImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(AddProductImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var image = ProductImage.Create(ProductImageId.New(), product.Id, ProductImageUrl.From(request.ImageUrl), request.SortOrder);
            product.AddImage(image, request.MakePrimary);
            return CommandResult.Ok(image.Id.Value);
        }, cancellationToken);
}
