using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Domain.Products;

public sealed class ProductReview
{
    private ProductReview()
    {
        UserId = null!;
    }

    private ProductReview(ProductReviewId id, ProductId productId, string userId,
        ProductReviewRating ratingValue, ProductReviewComment comment)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        Id = ProductReviewId.From(id.Value);
        ProductId = ProductId.From(productId.Value);
        UserId = userId.Trim();
        RatingValue = ProductReviewRating.From(ratingValue.Value);
        Comment = ProductReviewComment.From(comment.Value);
        CreatedAt = DateTime.UtcNow;
    }

    public ProductReviewId Id { get; private set; }
    public ProductId ProductId { get; private set; }
    public string UserId { get; private set; }
    public ProductReviewRating RatingValue { get; private set; }
    public ProductReviewComment Comment { get; private set; }
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public static ProductReview Create(ProductReviewId id, ProductId productId, string userId,
        ProductReviewRating ratingValue, ProductReviewComment comment) => new(id, productId, userId, ratingValue, comment);

    internal void ChangeContent(ProductReviewRating ratingValue, ProductReviewComment comment)
    {
        var validatedRating = ProductReviewRating.From(ratingValue.Value);
        var validatedComment = ProductReviewComment.From(comment.Value);
        RatingValue = validatedRating;
        Comment = validatedComment;
        UpdatedAt = DateTime.UtcNow;
    }
}
