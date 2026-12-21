using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class EntityTests
{
    [Fact]
    public void All_entity_factories_preserve_typed_identity_and_shared_audit_defaults()
    {
        var beforeCreation = DateTime.UtcNow;
        var entities = CreateEntities();
        var afterCreation = DateTime.UtcNow;

        foreach (var entity in entities)
        {
            Assert.InRange(entity.CreatedAt, beforeCreation, afterCreation);
            Assert.Equal(DateTimeKind.Utc, entity.CreatedAt.Kind);
            Assert.Null(entity.UpdatedAt);
            Assert.Null(entity.CreatedBy);
            Assert.Null(entity.UpdatedBy);
        }
    }

    [Fact]
    public void Base_constructor_rejects_default_identity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new GuidEntity(Guid.Empty));
        Assert.Throws<ArgumentNullException>(() => new StringEntity(null!));
    }

    [Fact]
    public void Creator_assignment_is_trimmed_idempotent_and_cannot_be_replaced()
    {
        foreach (var entity in CreateEntities())
        {
            var createdAt = entity.CreatedAt;
            entity.SetCreatedBy(" Creator-123 ");
            entity.SetCreatedBy("Creator-123");

            Assert.Throws<InvalidOperationException>(() => entity.SetCreatedBy("another-user"));
            Assert.Throws<InvalidOperationException>(() => entity.SetCreatedBy("creator-123"));
            Assert.Equal("Creator-123", entity.CreatedBy);
            Assert.Null(entity.UpdatedBy);
            Assert.Equal(createdAt, entity.CreatedAt);
            Assert.Null(entity.UpdatedAt);
        }
    }

    [Fact]
    public void Modifier_assignment_records_the_latest_user_without_changing_creator_or_timestamps()
    {
        foreach (var entity in CreateEntities())
        {
            var createdAt = entity.CreatedAt;
            entity.SetCreatedBy("creator");
            entity.SetUpdatedBy(" first-editor ");
            Assert.Equal("first-editor", entity.UpdatedBy);

            entity.SetUpdatedBy(" second-editor ");
            Assert.Equal("second-editor", entity.UpdatedBy);
            Assert.Equal("creator", entity.CreatedBy);
            Assert.Equal(createdAt, entity.CreatedAt);
            Assert.Null(entity.UpdatedAt);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t\r\n ")]
    public void Invalid_audit_users_do_not_change_existing_metadata(string? userId)
    {
        foreach (var entity in CreateEntities())
        {
            entity.SetCreatedBy("creator");
            entity.SetUpdatedBy("editor");
            var createdAt = entity.CreatedAt;

            Assert.ThrowsAny<ArgumentException>(() => entity.SetCreatedBy(userId!));
            Assert.ThrowsAny<ArgumentException>(() => entity.SetUpdatedBy(userId!));

            Assert.Equal("creator", entity.CreatedBy);
            Assert.Equal("editor", entity.UpdatedBy);
            Assert.Equal(createdAt, entity.CreatedAt);
            Assert.Null(entity.UpdatedAt);
        }
    }

    [Fact]
    public void Domain_mutations_preserve_creation_metadata_and_leave_modifier_for_save_time()
    {
        var brand = Brand.Create(BrandId.New(), BrandName.From("Brand"));
        var audit = (IAuditableEntity)brand;
        audit.SetCreatedBy("creator");
        var createdAt = brand.CreatedAt;
        var beforeChange = DateTime.UtcNow;

        brand.ChangeName(BrandName.From("Renamed"));

        Assert.Equal("creator", brand.CreatedBy);
        Assert.Null(brand.UpdatedBy);
        Assert.Equal(createdAt, brand.CreatedAt);
        Assert.NotNull(brand.UpdatedAt);
        Assert.InRange(brand.UpdatedAt.Value, beforeChange, DateTime.UtcNow);
        Assert.Equal(DateTimeKind.Utc, brand.UpdatedAt.Value.Kind);

        var updatedAt = brand.UpdatedAt;
        audit.SetUpdatedBy("editor");
        Assert.Equal("editor", brand.UpdatedBy);
        Assert.Equal(createdAt, brand.CreatedAt);
        Assert.Equal(updatedAt, brand.UpdatedAt);
    }

    [Fact]
    public void Save_time_auditing_keeps_aggregate_timestamps_and_review_author_unchanged()
    {
        var product = Product.Create(ProductId.New(), ProductName.From("Product"), default,
            ProductPrice.From(100), ProductSku.From("PRODUCT"));
        var review = ProductReview.Create(ProductReviewId.New(), product.Id, "review-author",
            ProductReviewRating.From(5), ProductReviewComment.From("Original"));
        product.AddReview(review);
        product.ChangeReviewContent(review.Id, ProductReviewRating.From(4), ProductReviewComment.From("Updated"));
        var productCreatedAt = product.CreatedAt;
        var productUpdatedAt = product.UpdatedAt;
        var reviewCreatedAt = review.CreatedAt;
        var reviewUpdatedAt = review.UpdatedAt;

        var productAudit = (IAuditableEntity)product;
        productAudit.SetCreatedBy("catalog-admin");
        productAudit.SetUpdatedBy("catalog-editor");
        Assert.Null(review.CreatedBy);
        Assert.Null(review.UpdatedBy);

        var reviewAudit = (IAuditableEntity)review;
        reviewAudit.SetCreatedBy("import-user");
        reviewAudit.SetUpdatedBy("moderator");

        Assert.Equal(productCreatedAt, product.CreatedAt);
        Assert.Equal(productUpdatedAt, product.UpdatedAt);
        Assert.Equal(reviewCreatedAt, review.CreatedAt);
        Assert.Equal(reviewUpdatedAt, review.UpdatedAt);
        Assert.Equal("import-user", review.CreatedBy);
        Assert.Equal("moderator", review.UpdatedBy);
        Assert.Equal("review-author", review.UserId);
        Assert.Equal("Updated", review.Comment.Value);
        Assert.Equal(4, review.RatingValue.Value);
        Assert.Equal(4m, product.AverageRating.Value);
        Assert.Same(review, Assert.Single(product.Reviews));
    }

    [Fact]
    public void Entity_equality_remains_based_on_object_reference()
    {
        var id = BrandId.New();
        var first = Brand.Create(id, BrandName.From("Brand"));
        var second = Brand.Create(id, first.Name);

        Assert.Equal(first.Id, second.Id);
        Assert.NotEqual(first, second);
        Assert.Equal(2, new HashSet<Brand> { first, second }.Count);
    }

    private static IReadOnlyList<IAuditableEntity> CreateEntities()
    {
        var productId = ProductId.New();
        var brandId = BrandId.New();
        var categoryId = CategoryId.New();
        var variantId = ProductVariantId.New();
        var imageId = ProductImageId.New();
        var reviewId = ProductReviewId.New();

        return
        [
            AssertIdentity(Product.Create(productId, ProductName.From("Product"), default,
                ProductPrice.From(100), ProductSku.From("PRODUCT")), productId),
            AssertIdentity(Brand.Create(brandId, BrandName.From("Brand")), brandId),
            AssertIdentity(Category.Create(categoryId, CategoryName.From("Category")), categoryId),
            AssertIdentity(ProductVariant.Create(variantId, productId, ProductVariantSize.From("Large"),
                ProductVariantColor.From("Blue"), ProductVariantSku.From("VARIANT"), default), variantId),
            AssertIdentity(ProductImage.Create(imageId, productId,
                ProductImageUrl.From("https://example.com/image.jpg")), imageId),
            AssertIdentity(ProductReview.Create(reviewId, productId, "review-author",
                ProductReviewRating.From(5), default), reviewId)
        ];
    }

    private static IAuditableEntity AssertIdentity<TId>(Entity<TId> entity, TId expectedId) where TId : notnull
    {
        Assert.Equal(expectedId, entity.Id);
        return entity;
    }

    private sealed class GuidEntity(Guid id) : Entity<Guid>(id);

    private sealed class StringEntity(string id) : Entity<string>(id);
}
