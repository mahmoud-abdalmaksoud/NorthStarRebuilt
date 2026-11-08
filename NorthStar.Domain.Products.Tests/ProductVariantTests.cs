using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class ProductVariantTests
{
    [Fact]
    public void Variant_factory_preserves_size_color_inventory_and_optional_price()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);

        Assert.Equal("32/34", variant.Size.Value);
        Assert.Equal("Navy Blue", variant.Color.Value);
        Assert.Equal("JACKET-NAVY-32", variant.VariantSKU.Value);
        Assert.Equal(10, variant.StockQuantity.Value);
        Assert.Null(variant.PriceOverride);
        Assert.Empty(variant.VariantImages);
        Assert.True(variant.IsActive);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, variant.CreatedAt.Kind);

        product.AddVariant(variant);
        product.ChangeVariantDetails(variant.Id, variant.Size, variant.Color,
            variant.VariantSKU, ProductPrice.From(120.125m));
        Assert.Equal(120.12m, variant.PriceOverride!.Value.Value);
        product.ChangeVariantDetails(variant.Id, variant.Size, variant.Color, variant.VariantSKU);
        Assert.Null(variant.PriceOverride);
        Assert.Equal(10, variant.StockQuantity.Value);
    }

    [Fact]
    public void Stock_adjustments_allow_exact_depletion_and_restocking()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        product.AddVariant(variant);

        product.ReduceVariantStock(variant.Id, 10);
        Assert.Equal(0, variant.StockQuantity.Value);
        product.RestockVariant(variant.Id, 3);
        Assert.Equal(3, variant.StockQuantity.Value);
        Assert.NotNull(variant.UpdatedAt);
        Assert.NotNull(product.UpdatedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Nonpositive_stock_adjustments_do_not_mutate_state(int quantity)
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        product.AddVariant(variant);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<ArgumentOutOfRangeException>(() => product.RestockVariant(variant.Id, quantity));
        Assert.Throws<ArgumentOutOfRangeException>(() => product.ReduceVariantStock(variant.Id, quantity));
        Assert.Equal(10, variant.StockQuantity.Value);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(updatedAt, product.UpdatedAt);
    }

    [Fact]
    public void Insufficient_stock_and_overflow_are_rejected_without_partial_changes()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        product.AddVariant(variant);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<InvalidOperationException>(() => product.ReduceVariantStock(variant.Id, 11));
        Assert.Throws<OverflowException>(() => product.RestockVariant(variant.Id, int.MaxValue));
        Assert.Equal(10, variant.StockQuantity.Value);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(updatedAt, product.UpdatedAt);
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductVariantStockQuantity.From(-1));
    }

    [Fact]
    public void Invalid_color_cannot_partially_change_size_or_price()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        product.AddVariant(variant);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<ArgumentNullException>(() => product.ChangeVariantDetails(variant.Id,
            ProductVariantSize.From("XL"), default, variant.VariantSKU, ProductPrice.From(120)));

        Assert.Equal("32/34", variant.Size.Value);
        Assert.Equal("Navy Blue", variant.Color.Value);
        Assert.Null(variant.PriceOverride);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(updatedAt, product.UpdatedAt);
    }

    [Fact]
    public void Variant_images_must_be_registered_with_the_product_and_cannot_be_duplicated()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        var image = CreateImage(product);
        product.AddVariant(variant);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<KeyNotFoundException>(() => product.AddVariantImage(variant.Id, image.Id));
        Assert.Empty(variant.VariantImages);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(updatedAt, product.UpdatedAt);

        product.AddImage(image);
        product.AddVariantImage(variant.Id, image.Id);
        Assert.Same(image, Assert.Single(variant.VariantImages));
        Assert.Throws<InvalidOperationException>(() => product.AddVariantImage(variant.Id, image.Id));
        Assert.Throws<NotSupportedException>(() => ((ICollection<ProductImage>)variant.VariantImages).Clear());

        Assert.True(product.RemoveVariantImage(variant.Id, image.Id));
        Assert.False(product.RemoveVariantImage(variant.Id, image.Id));
        Assert.Empty(variant.VariantImages);
        Assert.Same(image, Assert.Single(product.Images));
    }

    [Fact]
    public void Variant_cannot_reference_another_products_image()
    {
        var product = CreateProduct();
        var other = CreateProduct();
        var variant = CreateVariant(product);
        var foreignImage = CreateImage(other);
        product.AddVariant(variant);
        other.AddImage(foreignImage);

        Assert.Throws<KeyNotFoundException>(() => product.AddVariantImage(variant.Id, foreignImage.Id));
        Assert.Empty(variant.VariantImages);
    }

    [Fact]
    public void Removing_product_image_clears_all_variant_references()
    {
        var product = CreateProduct();
        var first = CreateVariant(product);
        var second = ProductVariant.Create(ProductVariantId.New(), product.Id, first.Size, first.Color,
            ProductVariantSku.From("SECOND"), default);
        var image = CreateImage(product);
        product.AddVariant(first);
        product.AddVariant(second);
        product.AddImage(image);
        product.AddVariantImage(first.Id, image.Id);
        product.AddVariantImage(second.Id, image.Id);

        product.RemoveImage(image.Id);

        Assert.Empty(first.VariantImages);
        Assert.Empty(second.VariantImages);
        Assert.Empty(product.Images);
    }

    [Fact]
    public void Detached_variant_with_an_orphan_image_cannot_be_reattached()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        var image = CreateImage(product);
        product.AddVariant(variant);
        product.AddImage(image);
        product.AddVariantImage(variant.Id, image.Id);
        product.RemoveVariant(variant.Id);
        product.RemoveImage(image.Id);

        Assert.Throws<InvalidOperationException>(() => product.AddVariant(variant));
        Assert.Empty(product.Variants);
    }

    [Fact]
    public void Review_preserves_string_identity_and_enforces_500_character_comment_limit()
    {
        var review = ProductReview.Create(ProductReviewId.New(), ProductId.New(), " customer-123 ",
            ProductReviewRating.From(5), ProductReviewComment.From(new string('a', 500)));

        Assert.Equal("customer-123", review.UserId);
        Assert.Equal(5, review.RatingValue.Value);
        Assert.Equal(500, review.Comment.Value.Length);
        Assert.Throws<ArgumentException>(() => ProductReviewComment.From(new string('a', 501)));
        Assert.Throws<ArgumentException>(() => ProductReview.Create(ProductReviewId.New(), ProductId.New(),
            " ", ProductReviewRating.From(5), default));
    }

    private static Product CreateProduct() => Product.Create(ProductId.New(), ProductName.From("Jacket"),
        default, ProductPrice.From(100), ProductSku.From("JACKET"));

    private static ProductVariant CreateVariant(Product product) => ProductVariant.Create(
        ProductVariantId.New(), product.Id, ProductVariantSize.From(" 32/34 "),
        ProductVariantColor.From(" Navy Blue "), ProductVariantSku.From(" jacket-navy-32 "),
        ProductVariantStockQuantity.From(10));

    private static ProductImage CreateImage(Product product) => ProductImage.Create(
        ProductImageId.New(), product.Id, ProductImageUrl.From("https://example.com/jacket.jpg"));
}
