using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Configurations;

public sealed class ProductReviewConfiguration : IEntityTypeConfiguration<ProductReview>
{
    public void Configure(EntityTypeBuilder<ProductReview> builder)
    {
        builder.ConfigureEntity(CatalogConverters.ReviewId);
        builder.ToTable("ProductReviews", table =>
            table.HasCheckConstraint("CK_ProductReviews_RatingValue", "[RatingValue] BETWEEN 1 AND 5"));
        builder.Property(review => review.ProductId).HasConversion(CatalogConverters.ProductId);
        builder.Property(review => review.UserId).IsRequired();
        builder.Property(review => review.RatingValue).HasConversion(rating => rating.Value, value => ProductReviewRating.From(value)).IsRequired();
        builder.Property(review => review.Comment).HasConversion(comment => comment.Value, value => ProductReviewComment.From(value))
            .HasMaxLength(ProductReviewComment.MaxLength).IsRequired();
    }
}
