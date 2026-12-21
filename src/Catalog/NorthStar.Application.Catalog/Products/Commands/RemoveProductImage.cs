using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RemoveProductImage(Guid ProductId, string ExpectedVersion, Guid ImageId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RemoveProductImageValidator : ProductCommandValidator<RemoveProductImage>
{
    public RemoveProductImageValidator()
    {
        RuleFor(command => command.ImageId).NotEmpty();
    }
}

public sealed class RemoveProductImageHandler(ProductCommandExecutor executor) : IRequestHandler<RemoveProductImage, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(RemoveProductImage request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            return product.RemoveImage(ProductImageId.From(request.ImageId))
                ? CommandResult.Ok(request.ImageId) : CommandResult.Missing("Image");
        }, cancellationToken);
}
