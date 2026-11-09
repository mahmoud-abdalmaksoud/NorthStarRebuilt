using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record RemoveProductReview(Guid ProductId, string ExpectedVersion, Guid ReviewId) : ProductCommand(ProductId, ExpectedVersion);

public sealed class RemoveProductReviewValidator : ProductCommandValidator<RemoveProductReview>
{
    public RemoveProductReviewValidator()
    {
        RuleFor(command => command.ReviewId).NotEmpty();
    }
}

public sealed class RemoveProductReviewHandler(ProductCommandExecutor executor) : IRequestHandler<RemoveProductReview, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(RemoveProductReview request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            return product.RemoveReview(ProductReviewId.From(request.ReviewId))
                ? CommandResult.Ok(request.ReviewId) : CommandResult.Missing("Review");
        }, cancellationToken);
}
