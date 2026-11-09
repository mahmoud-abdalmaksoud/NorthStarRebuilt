using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record SetPrimaryProductImage(Guid ProductId, string ExpectedVersion, Guid ImageId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class SetPrimaryProductImageValidator : ProductCommandValidator<SetPrimaryProductImage>
{
    public SetPrimaryProductImageValidator()
    {
        RuleFor(command => command.ImageId).NotEmpty();
    }
}

public sealed class SetPrimaryProductImageHandler(ProductCommandExecutor executor) : IRequestHandler<SetPrimaryProductImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(SetPrimaryProductImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            if (!product.Images.Any(item => item.Id.Value == request.ImageId)) return CommandResult.Missing("Image");
            product.SetPrimaryImage(ProductImageId.From(request.ImageId));
            return CommandResult.Ok(request.ImageId);
        }, cancellationToken);
}
