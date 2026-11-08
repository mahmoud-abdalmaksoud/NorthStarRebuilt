using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Domain.Products.Tests;

public sealed class ProductTests
{
    [Fact]
    public void New_product_has_initialized_read_only_collections_and_valid_defaults()
    {
        var product = CreateProduct();

        Assert.True(product.IsActive);
        Assert.False(product.IsFeatured);
        Assert.Null(product.DiscountPrice);
        Assert.Null(product.UpdatedAt);
        Assert.Equal(DateTimeKind.Utc, product.CreatedAt.Kind);
        Assert.Equal(0m, product.AverageRating.Value);
        Assert.Empty(product.Variants);
        Assert.Empty(product.Images);
        Assert.Empty(product.Reviews);
        Assert.Throws<NotSupportedException>(() =>
            ((ICollection<ProductVariant>)product.Variants).Add(CreateVariant(product)));
        Assert.Throws<NotSupportedException>(() =>
            ((ICollection<ProductImage>)product.Images).Add(CreateImage(product)));
        Assert.Throws<NotSupportedException>(() =>
            ((ICollection<ProductReview>)product.Reviews).Add(CreateReview(product, 5)));
    }

    [Fact]
    public void Invalid_defaults_cannot_bypass_product_value_object_validation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Product.Create(default,
            ProductName.From("Product"), default, default, ProductSku.From("SKU")));
        Assert.Throws<ArgumentNullException>(() => Product.Create(ProductId.New(),
            default, default, default, ProductSku.From("SKU")));
        Assert.Throws<ArgumentNullException>(() => Product.Create(ProductId.New(),
            ProductName.From("Product"), default, default, default));

        var product = CreateProduct();
        Assert.Throws<ArgumentNullException>(() => product.ChangeName(default));
        Assert.Throws<ArgumentNullException>(() => product.ChangeSku(default));
        Assert.Equal("Product", product.Name.Value);
        Assert.Equal("PRODUCT", product.SKU.Value);
        Assert.Null(product.UpdatedAt);
    }

    [Fact]
    public void Price_changes_enforce_discount_invariant_without_partial_mutation()
    {
        var product = CreateProduct();
        product.SetDiscountPrice(ProductPrice.From(80m));
        var updatedAt = product.UpdatedAt;

        Assert.Throws<InvalidOperationException>(() => product.ChangeBasePrice(ProductPrice.From(79m)));
        Assert.Throws<ArgumentOutOfRangeException>(() => product.SetDiscountPrice(ProductPrice.From(101m)));
        Assert.Equal(100m, product.BasePrice.Value);
        Assert.Equal(80m, product.DiscountPrice!.Value.Value);
        Assert.Equal(updatedAt, product.UpdatedAt);

        product.SetDiscountPrice(null);
        product.ChangeBasePrice(ProductPrice.From(79.125m));
        Assert.Null(product.DiscountPrice);
        Assert.Equal(79.12m, product.BasePrice.Value);

        product.SetDiscountPrice(ProductPrice.From(0));
        Assert.Equal(0m, product.DiscountPrice!.Value.Value);
    }

    [Fact]
    public void Variants_reject_duplicate_identity_and_normalized_skus()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product, "variant");
        product.AddVariant(variant);
        var updatedAt = product.UpdatedAt;

        Assert.Throws<InvalidOperationException>(() => product.AddVariant(
            ProductVariant.Create(variant.Id, product.Id, variant.Size, variant.Color,
                ProductVariantSku.From("OTHER"), variant.StockQuantity, variant.PriceOverride)));
        Assert.Throws<InvalidOperationException>(() => product.AddVariant(CreateVariant(product, " VARIANT ")));
        Assert.Throws<InvalidOperationException>(() => product.AddVariant(CreateVariant(product, "product")));
        Assert.Single(product.Variants);
        Assert.Equal(updatedAt, product.UpdatedAt);
    }

    [Fact]
    public void Product_and_variant_sku_changes_preserve_uniqueness()
    {
        var product = CreateProduct();
        var first = CreateVariant(product, "FIRST");
        var second = CreateVariant(product, "SECOND");
        product.AddVariant(first);
        product.AddVariant(second);

        Assert.Throws<InvalidOperationException>(() => product.ChangeSku(ProductSku.From(first.VariantSKU.Value)));
        Assert.Throws<InvalidOperationException>(() => product.ChangeVariantDetails(
            first.Id, ProductVariantSize.From("XL"), first.Color, second.VariantSKU, ProductPrice.From(5)));
        Assert.Throws<InvalidOperationException>(() => product.ChangeVariantDetails(
            first.Id, first.Size, first.Color, ProductVariantSku.From(product.SKU.Value), first.PriceOverride));
        Assert.Equal("Large", first.Size.Value);
        Assert.Equal("FIRST", first.VariantSKU.Value);
        Assert.Equal("PRODUCT", product.SKU.Value);

        product.ChangeVariantDetails(first.Id, ProductVariantSize.From("XL"),
            ProductVariantColor.From("Black"), first.VariantSKU, ProductPrice.From(50));
        product.SetVariantActive(first.Id, false);
        Assert.Equal("XL", first.Size.Value);
        Assert.Equal("Black", first.Color.Value);
        Assert.Equal(50m, first.PriceOverride!.Value.Value);
        Assert.False(first.IsActive);
        Assert.NotNull(first.UpdatedAt);
        product.SetVariantActive(first.Id, true);
        Assert.True(first.IsActive);
    }

    [Fact]
    public void Invalid_child_changes_leave_all_fields_and_timestamps_unchanged()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        var review = CreateReview(product, 5);
        var image = CreateImage(product);
        product.AddVariant(variant);
        product.AddReview(review);
        product.AddImage(image);
        var updatedAt = product.UpdatedAt;
        var imageUpdatedAt = image.UpdatedAt;

        Assert.Throws<ArgumentNullException>(() =>
            product.ChangeVariantDetails(variant.Id, ProductVariantSize.From("XL"), variant.Color, default, variant.PriceOverride));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            product.ChangeReviewContent(review.Id, default, ProductReviewComment.From("Changed")));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            product.ChangeImageDetails(image.Id, ProductImageUrl.From("https://example.com/changed.jpg"), -1));
        Assert.Throws<ArgumentNullException>(() => product.ChangeImageDetails(image.Id, default, 2));

        Assert.Equal("Large", variant.Size.Value);
        Assert.Null(variant.UpdatedAt);
        Assert.Equal(5, review.RatingValue.Value);
        Assert.Equal("Review", review.Comment.Value);
        Assert.Null(review.UpdatedAt);
        Assert.Equal("https://example.com/image.jpg", image.ImageUrl.Value);
        Assert.Equal(0, image.SortOrder);
        Assert.Equal(imageUpdatedAt, image.UpdatedAt);
        Assert.Equal(5m, product.AverageRating.Value);
        Assert.Equal(updatedAt, product.UpdatedAt);
    }

    [Fact]
    public void Children_cannot_be_added_to_or_removed_from_another_product()
    {
        var owner = CreateProduct();
        var other = CreateProduct();
        var variant = CreateVariant(owner);
        var image = CreateImage(owner);
        var review = CreateReview(owner, 5);

        Assert.Throws<InvalidOperationException>(() => other.AddVariant(variant));
        Assert.Throws<InvalidOperationException>(() => other.AddImage(image));
        Assert.Throws<InvalidOperationException>(() => other.AddReview(review));
        Assert.Throws<InvalidOperationException>(() => other.RemoveVariant(variant));
        Assert.Throws<InvalidOperationException>(() => other.RemoveImage(image));
        Assert.Throws<InvalidOperationException>(() => other.RemoveReview(review));
        Assert.Empty(other.Variants);
        Assert.Empty(other.Images);
        Assert.Empty(other.Reviews);
        Assert.Null(other.UpdatedAt);
    }

    [Fact]
    public void Removal_uses_entity_identity_instead_of_object_reference()
    {
        var product = CreateProduct();
        var variant = CreateVariant(product);
        product.AddVariant(variant);
        var sameIdentity = ProductVariant.Create(variant.Id, product.Id, variant.Size, variant.Color,
            variant.VariantSKU, variant.StockQuantity, variant.PriceOverride);

        Assert.True(product.RemoveVariant(sameIdentity));
        Assert.False(product.RemoveVariant(variant.Id));
        Assert.Empty(product.Variants);
    }

    [Fact]
    public void Review_changes_and_removal_recalculate_average_including_empty_state()
    {
        var product = CreateProduct();
        var first = CreateReview(product, 5);
        var second = CreateReview(product, 4);
        var third = CreateReview(product, 2);

        product.AddReview(first);
        product.AddReview(second);
        product.AddReview(third);
        Assert.Equal(3.67m, product.AverageRating.Value);

        product.ChangeReviewContent(third.Id, ProductReviewRating.From(3), ProductReviewComment.From("Updated"));
        Assert.Equal(4m, product.AverageRating.Value);
        Assert.Equal("Updated", third.Comment.Value);
        Assert.NotNull(third.UpdatedAt);

        Assert.True(product.RemoveReview(first.Id));
        Assert.Equal(3.5m, product.AverageRating.Value);
        Assert.True(product.RemoveReview(second));
        Assert.Equal(3m, product.AverageRating.Value);
        Assert.True(product.RemoveReview(third.Id));
        Assert.Equal(0m, product.AverageRating.Value);
        Assert.False(product.RemoveReview(third.Id));
    }

    [Fact]
    public void Duplicate_review_identity_cannot_change_rating()
    {
        var product = CreateProduct();
        var review = CreateReview(product, 5);
        product.AddReview(review);
        var duplicate = ProductReview.Create(review.Id, product.Id, Guid.NewGuid().ToString(),
            ProductReviewRating.From(1), default);

        Assert.Throws<InvalidOperationException>(() => product.AddReview(duplicate));
        Assert.Single(product.Reviews);
        Assert.Equal(5m, product.AverageRating.Value);
    }

    [Fact]
    public void Images_keep_exactly_one_primary_and_promote_lowest_sort_order_on_removal()
    {
        var product = CreateProduct();
        var first = CreateImage(product, 2);
        var second = CreateImage(product, 1);
        var third = CreateImage(product, 0);
        product.AddImage(first);
        product.AddImage(second);
        product.AddImage(third);
        Assert.True(first.IsMain);
        Assert.Single(product.Images, image => image.IsMain);

        product.SetPrimaryImage(second.Id);
        Assert.True(second.IsMain);
        Assert.False(first.IsMain);
        Assert.True(product.RemoveImage(second.Id));
        Assert.True(third.IsMain);
        Assert.False(second.IsMain);
        Assert.Single(product.Images, image => image.IsMain);

        product.RemoveImage(third.Id);
        Assert.True(first.IsMain);
        product.RemoveImage(first);
        Assert.Empty(product.Images);
        Assert.False(product.RemoveImage(first.Id));
    }

    [Fact]
    public void Reattached_images_obey_primary_selection_and_duplicate_ids_are_rejected()
    {
        var product = CreateProduct();
        var first = CreateImage(product);
        var second = CreateImage(product);
        product.AddImage(first);
        product.AddImage(second, makePrimary: true);
        Assert.False(first.IsMain);
        Assert.True(second.IsMain);

        product.RemoveImage(second.Id);
        product.AddImage(second);
        Assert.True(first.IsMain);
        Assert.False(second.IsMain);

        var duplicate = ProductImage.Create(first.Id, product.Id, ProductImageUrl.From("https://example.com/other.jpg"));
        Assert.Throws<InvalidOperationException>(() => product.AddImage(duplicate, makePrimary: true));
        Assert.Equal(2, product.Images.Count);
        Assert.Single(product.Images, image => image.IsMain);
    }

    [Fact]
    public void Image_changes_are_applied_through_the_aggregate()
    {
        var product = CreateProduct();
        var image = CreateImage(product);
        product.AddImage(image);

        product.ChangeImageDetails(image.Id, ProductImageUrl.From("https://example.com/changed.jpg"), 10);

        Assert.Equal("https://example.com/changed.jpg", image.ImageUrl.Value);
        Assert.Equal(10, image.SortOrder);
        Assert.NotNull(image.UpdatedAt);
        Assert.NotNull(product.UpdatedAt);
    }

    [Fact]
    public void Missing_child_updates_do_not_mutate_product()
    {
        var product = CreateProduct();
        Assert.Throws<KeyNotFoundException>(() => product.SetVariantActive(ProductVariantId.New(), false));
        Assert.Throws<KeyNotFoundException>(() => product.ChangeVariantDetails(ProductVariantId.New(),
            ProductVariantSize.From("Large"), ProductVariantColor.From("Blue"), ProductVariantSku.From("V"), ProductPrice.From(1)));
        Assert.Throws<KeyNotFoundException>(() => product.SetPrimaryImage(ProductImageId.New()));
        Assert.Throws<KeyNotFoundException>(() => product.ChangeImageDetails(ProductImageId.New(),
            ProductImageUrl.From("https://example.com/image.jpg"), 0));
        Assert.Throws<KeyNotFoundException>(() => product.ChangeReviewContent(ProductReviewId.New(),
            ProductReviewRating.From(5), default));
        Assert.False(product.RemoveVariant(ProductVariantId.New()));
        Assert.False(product.RemoveImage(ProductImageId.New()));
        Assert.False(product.RemoveReview(ProductReviewId.New()));
        Assert.Null(product.UpdatedAt);
    }

    [Fact]
    public void Product_supports_catalog_assignment_and_lifecycle_changes()
    {
        var product = CreateProduct();
        var brand = Brand.Create(BrandId.New(), BrandName.From("Brand"));
        var category = Category.Create(CategoryId.New(), CategoryName.From("Category"));
        product.AssignBrand(brand);
        product.AssignCategory(category);
        product.ChangeName(ProductName.From(" Renamed "));
        product.ChangeDescription(ProductDescription.From(" Description "));
        product.SetFeatured(true);
        product.Deactivate();

        Assert.Same(brand, product.Brand);
        Assert.Same(category, product.Category);
        Assert.Equal("Renamed", product.Name.Value);
        Assert.Equal("Description", product.Description.Value);
        Assert.True(product.IsFeatured);
        Assert.False(product.IsActive);
        Assert.NotNull(product.UpdatedAt);

        product.Activate();
        product.AssignBrand(null);
        product.AssignCategory(null);
        Assert.True(product.IsActive);
        Assert.Null(product.Brand);
        Assert.Null(product.Category);
    }

    private static Product CreateProduct() => Product.Create(ProductId.New(), ProductName.From("Product"),
        ProductDescription.From(null), ProductPrice.From(100), ProductSku.From("PRODUCT"));

    private static ProductVariant CreateVariant(Product product, string sku = "VARIANT") =>
        ProductVariant.Create(ProductVariantId.New(), product.Id, ProductVariantSize.From("Large"),
            ProductVariantColor.From("Blue"), ProductVariantSku.From(sku), ProductVariantStockQuantity.From(10));

    private static ProductImage CreateImage(Product product, int sortOrder = 0) =>
        ProductImage.Create(ProductImageId.New(), product.Id, ProductImageUrl.From("https://example.com/image.jpg"), sortOrder);

    private static ProductReview CreateReview(Product product, int rating) =>
        ProductReview.Create(ProductReviewId.New(), product.Id, Guid.NewGuid().ToString(),
            ProductReviewRating.From(rating), ProductReviewComment.From("Review"));
}
