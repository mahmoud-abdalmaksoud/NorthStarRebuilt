using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record AssignVariantImage(Guid ProductId, string ExpectedVersion, Guid VariantId, Guid ImageId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class AssignVariantImageValidator : ProductCommandValidator<AssignVariantImage>
{
    public AssignVariantImageValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.ImageId).NotEmpty();
    }
}

public sealed class AssignVariantImageHandler(ProductCommandExecutor executor) : IRequestHandler<AssignVariantImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(AssignVariantImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var variant = product.Variants.SingleOrDefault(item => item.Id.Value == request.VariantId);
            if (variant is null) return CommandResult.Missing("Variant");
            if (!product.Images.Any(item => item.Id.Value == request.ImageId)) return CommandResult.Missing("Image");
            if (variant.VariantImages.Any(item => item.Id.Value == request.ImageId))
                return Result<Guid?>.Failure(Error.Conflict("catalog.image_already_assigned", "The image is already assigned to this variant."));
            product.AddVariantImage(variant.Id, ProductImageId.From(request.ImageId));
            return CommandResult.Ok(request.ImageId);
        }, cancellationToken);
}
