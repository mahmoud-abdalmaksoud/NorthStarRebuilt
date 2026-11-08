using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class ValueObjectTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(6)]
    public void Review_rating_rejects_values_outside_one_to_five(int rating)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReviewRating.From(rating));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Review_rating_accepts_boundaries(int rating)
    {
        Assert.Equal(rating, ProductReviewRating.From(rating).Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("image.jpg")]
    [InlineData("/images/image.jpg")]
    [InlineData("ftp://example.com/image.jpg")]
    [InlineData("javascript:alert(1)")]
    public void Image_url_rejects_blank_relative_and_non_http_urls(string url)
    {
        Assert.Throws<ArgumentException>(() => ProductImageUrl.From(url));
    }

    [Theory]
    [InlineData(" http://example.com/image.jpg ", "http://example.com/image.jpg")]
    [InlineData("https://example.com/image.jpg", "https://example.com/image.jpg")]
    public void Image_url_accepts_http_and_https_and_trims_input(string input, string expected)
    {
        Assert.Equal(expected, ProductImageUrl.From(input).Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void Required_names_reject_blank_input(string value)
    {
        Assert.Throws<ArgumentException>(() => BrandName.From(value));
        Assert.Throws<ArgumentException>(() => CategoryName.From(value));
        Assert.Throws<ArgumentException>(() => ProductVariantSize.From(value));
        Assert.Throws<ArgumentException>(() => ProductVariantColor.From(value));
        Assert.Throws<ArgumentException>(() => ProductName.From(value));
    }

    [Fact]
    public void Text_values_enforce_length_limits_and_normalize_optional_content()
    {
        Assert.Throws<ArgumentException>(() => BrandName.From(new string('a', BrandName.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => CategoryName.From(new string('a', CategoryName.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => ProductVariantSize.From(new string('a', ProductVariantSize.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => ProductVariantColor.From(new string('a', ProductVariantColor.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => ProductReviewComment.From(new string('a', ProductReviewComment.MaxLength + 1)));
        Assert.Throws<ArgumentException>(() => ProductImageUrl.From("https://example.com/" + new string('a', ProductImageUrl.MaxLength)));
        Assert.Equal(string.Empty, ProductReviewComment.From(null).Value);
        Assert.Equal("Comment", ProductReviewComment.From(" Comment ").Value);
        Assert.Equal(ProductReviewComment.MaxLength,
            ProductReviewComment.From(new string('a', ProductReviewComment.MaxLength)).Value.Length);
        Assert.Equal(BrandName.MaxLength, BrandName.From(new string('a', BrandName.MaxLength)).Value.Length);
    }

    [Fact]
    public void Typed_ids_reject_empty_values_and_compare_by_value()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductId.From(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => BrandId.From(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => CategoryId.From(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductVariantId.From(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductImageId.From(Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductReviewId.From(Guid.Empty));

        var id = Guid.NewGuid();
        Assert.Equal(ProductId.From(id), ProductId.From(id));
        Assert.Equal(BrandId.From(id), BrandId.From(id));
        Assert.Equal(CategoryId.From(id), CategoryId.From(id));
        Assert.Equal(ProductVariantId.From(id), ProductVariantId.From(id));
        Assert.Equal(ProductImageId.From(id), ProductImageId.From(id));
        Assert.Equal(ProductReviewId.From(id), ProductReviewId.From(id));
    }

    [Fact]
    public void Prices_reject_negative_values_and_round_consistently()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductPrice.From(-0.001m));
        Assert.Equal(0m, ProductPrice.From(0m).Value);
        Assert.Equal(12.34m, ProductPrice.From(12.345m).Value);
        Assert.Equal(12.36m, ProductPrice.From(12.355m).Value);
    }

    [Fact]
    public void Sku_normalization_supports_case_insensitive_identity_checks()
    {
        Assert.Equal(ProductSku.From(" variant-1 "), ProductSku.From("VARIANT-1"));
        Assert.Throws<ArgumentException>(() => ProductSku.From("invalid sku"));
    }
}
