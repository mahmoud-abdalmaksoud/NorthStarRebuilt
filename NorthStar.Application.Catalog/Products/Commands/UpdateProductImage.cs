using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record UpdateProductImage(Guid ProductId, string ExpectedVersion, Guid ImageId, string ImageUrl, int SortOrder) : ProductCommand(ProductId, ExpectedVersion);

public sealed class UpdateProductImageValidator : ProductCommandValidator<UpdateProductImage>
{
    public UpdateProductImageValidator()
    {
        RuleFor(command => command.ImageId).NotEmpty();
        RuleFor(command => command.ImageUrl).Must(ProductInput.Url).WithMessage("A valid HTTP or HTTPS image URL is required.");
        RuleFor(command => command.SortOrder).GreaterThanOrEqualTo(0);
    }
}

public sealed class UpdateProductImageHandler(ProductCommandExecutor executor) : IRequestHandler<UpdateProductImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(UpdateProductImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.Images.Any(item => item.Id.Value == request.ImageId)) return CommandResult.Missing("Image");
            product.ChangeImageDetails(ProductImageId.From(request.ImageId), ProductImageUrl.From(request.ImageUrl), request.SortOrder);
            return CommandResult.Ok(request.ImageId);
        }, cancellationToken);
}
