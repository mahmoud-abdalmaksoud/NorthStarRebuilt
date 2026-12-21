using FluentValidation;
using MediatR;
using NorthStar.Application.Catalog.Common;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Application.Catalog.Products.Commands;

public sealed record AddProductReview(Guid ProductId, string ExpectedVersion, string UserId, int Rating,
    string? Comment) : ProductCommand(ProductId, ExpectedVersion);

public sealed class AddProductReviewValidator : ProductCommandValidator<AddProductReview>
{
    public AddProductReviewValidator()
    {
        RuleFor(command => command.UserId).NotEmpty().MaximumLength(128);
        RuleFor(command => command.Rating).InclusiveBetween(1, 5);
        RuleFor(command => command.Comment).Must(comment => (comment?.Trim().Length ?? 0) <= ProductReviewComment.MaxLength);
    }
}

public sealed class AddProductReviewHandler(ProductCommandExecutor executor)
    : IRequestHandler<AddProductReview, Result<ProductMutationResult>>
{
    public Task<Result<ProductMutationResult>> Handle(AddProductReview request, CancellationToken cancellationToken) =>
        executor.ApplyAsync(request.ProductId, request.ExpectedVersion, product =>
        {
            var review = ProductReview.Create(ProductReviewId.New(), product.Id, request.UserId,
                ProductReviewRating.From(request.Rating), ProductReviewComment.From(request.Comment));
            product.AddReview(review);
            return CommandResult.Ok(review.Id.Value);
        }, cancellationToken);
}
