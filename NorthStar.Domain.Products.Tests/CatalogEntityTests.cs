using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class CatalogEntityTests
{
    [Fact]
    public void Brand_and_category_have_validated_names_and_lifecycle_behavior()
    {
        var brand = Brand.Create(BrandId.New(), BrandName.From(" Brand "));
        var category = Category.Create(CategoryId.New(), CategoryName.From(" Category "));
        Assert.Equal("Brand", brand.Name.Value);
        Assert.Equal("Category", category.Name.Value);
        Assert.True(brand.IsActive);
        Assert.True(category.IsActive);
        Assert.Null(brand.UpdatedAt);
        Assert.Null(category.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, brand.CreatedAt.Kind);
        Assert.Equal(DateTimeKind.Utc, category.CreatedAt.Kind);

        brand.ChangeName(BrandName.From(" New brand "));
        category.ChangeName(CategoryName.From(" New category "));
        brand.Deactivate();
        category.Deactivate();
        Assert.Equal("New brand", brand.Name.Value);
        Assert.Equal("New category", category.Name.Value);
        Assert.False(brand.IsActive);
        Assert.False(category.IsActive);
        Assert.NotNull(brand.UpdatedAt);
        Assert.NotNull(category.UpdatedAt);

        brand.Activate();
        category.Activate();
        Assert.True(brand.IsActive);
        Assert.True(category.IsActive);

        Assert.Throws<ArgumentNullException>(() => brand.ChangeName(default));
        Assert.Throws<ArgumentNullException>(() => category.ChangeName(default));
        Assert.Equal("New brand", brand.Name.Value);
        Assert.Equal("New category", category.Name.Value);
    }

    [Fact]
    public void Every_entity_rejects_default_required_identity()
    {
        var productId = ProductId.New();
        Assert.Throws<ArgumentOutOfRangeException>(() => Brand.Create(default, BrandName.From("Brand")));
        Assert.Throws<ArgumentOutOfRangeException>(() => Category.Create(default, CategoryName.From("Category")));
        Assert.Throws<ArgumentNullException>(() => Brand.Create(BrandId.New(), default));
        Assert.Throws<ArgumentNullException>(() => Category.Create(CategoryId.New(), default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductVariant.Create(default, productId,
            ProductVariantSize.From("Large"), ProductVariantColor.From("Blue"), ProductVariantSku.From("SKU"), default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductVariant.Create(ProductVariantId.New(), default,
            ProductVariantSize.From("Large"), ProductVariantColor.From("Blue"), ProductVariantSku.From("SKU"), default));
        Assert.Throws<ArgumentNullException>(() => ProductVariant.Create(ProductVariantId.New(), productId,
            default, ProductVariantColor.From("Blue"), ProductVariantSku.From("SKU"), default));
        Assert.Throws<ArgumentNullException>(() => ProductVariant.Create(ProductVariantId.New(), productId,
            ProductVariantSize.From("Large"), default, ProductVariantSku.From("SKU"), default));
        Assert.Throws<ArgumentNullException>(() => ProductVariant.Create(ProductVariantId.New(), productId,
            ProductVariantSize.From("Large"), ProductVariantColor.From("Blue"), default, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductImage.Create(default, productId,
            ProductImageUrl.From("https://example.com/image.jpg")));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductImage.Create(ProductImageId.New(), default,
            ProductImageUrl.From("https://example.com/image.jpg")));
        Assert.Throws<ArgumentNullException>(() => ProductImage.Create(ProductImageId.New(), productId, default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductImage.Create(ProductImageId.New(), productId,
            ProductImageUrl.From("https://example.com/image.jpg"), -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReview.Create(default, productId,
            Guid.NewGuid().ToString(), ProductReviewRating.From(5), default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReview.Create(ProductReviewId.New(), default,
            Guid.NewGuid().ToString(), ProductReviewRating.From(5), default));
        Assert.Throws<ArgumentException>(() => ProductReview.Create(ProductReviewId.New(), productId,
            string.Empty, ProductReviewRating.From(5), default));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReview.Create(ProductReviewId.New(), productId,
            Guid.NewGuid().ToString(), default, default));
    }
}
