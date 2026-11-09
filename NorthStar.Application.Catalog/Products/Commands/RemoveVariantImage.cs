using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RemoveVariantImage(Guid ProductId, string ExpectedVersion, Guid VariantId, Guid ImageId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RemoveVariantImageValidator : ProductCommandValidator<RemoveVariantImage>
{
    public RemoveVariantImageValidator()
    {
        RuleFor(command => command.VariantId).NotEmpty();
        RuleFor(command => command.ImageId).NotEmpty();
    }
}

public sealed class RemoveVariantImageHandler(ProductCommandExecutor executor) : IRequestHandler<RemoveVariantImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(RemoveVariantImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.Variants.Any(item => item.Id.Value == request.VariantId)) return CommandResult.Missing("Variant");
            return product.RemoveVariantImage(ProductVariantId.From(request.VariantId), ProductImageId.From(request.ImageId))
                ? CommandResult.Ok(request.ImageId) : CommandResult.Missing("Variant image");
        }, cancellationToken);
}
