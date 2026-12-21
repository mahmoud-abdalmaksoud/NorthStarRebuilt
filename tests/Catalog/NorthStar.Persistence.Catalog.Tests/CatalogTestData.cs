using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;

namespace NorthStar.Persistence.Catalog.Tests;

internal static class CatalogTestData
{
    internal static Product CreateProduct(string sku = "PRODUCT") => Product.Create(
        ProductId.New(), ProductName.From("Jacket"), ProductDescription.From("Water resistant"),
        ProductPrice.From(100.12m), ProductSku.From(sku));

    internal static ProductVariant CreateVariant(Product product, string sku = "VARIANT", decimal? price = null) =>
        ProductVariant.Create(ProductVariantId.New(), product.Id, ProductVariantSize.From("Large"),
            ProductVariantColor.From("Navy Blue"), ProductVariantSku.From(sku),
            ProductVariantStockQuantity.From(10), price.HasValue ? ProductPrice.From(price.Value) : null);

    internal static ProductImage CreateImage(Product product, int sortOrder = 0) =>
        ProductImage.Create(ProductImageId.New(), product.Id,
            ProductImageUrl.From($"https://example.com/{Guid.NewGuid():N}.jpg"), sortOrder);

    internal static Product CreateAggregate()
    {
        var parent = Category.Create(CategoryId.New(), CategoryName.From("Clothing"));
        var category = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), parent);
        var brand = Brand.Create(BrandId.New(), BrandName.From("North Star"));
        var product = CreateProduct();
        product.AssignCategory(category);
        product.AssignBrand(brand);
        product.SetDiscountPrice(ProductPrice.From(90.12m));
        product.SetFeatured(true);
        product.Deactivate();

        var first = CreateVariant(product, "VARIANT-A", 120.12m);
        var second = CreateVariant(product, "VARIANT-B");
        product.AddVariant(first);
        product.AddVariant(second);
        var firstImage = CreateImage(product, 2);
        var secondImage = CreateImage(product, 1);
        product.AddImage(firstImage);
        product.AddImage(secondImage, makePrimary: true);
        product.AddVariantImage(first.Id, firstImage.Id);
        product.AddVariantImage(second.Id, firstImage.Id);

        var firstReview = ProductReview.Create(ProductReviewId.New(), product.Id, "author-1",
            ProductReviewRating.From(5), ProductReviewComment.From("Great"));
        var secondReview = ProductReview.Create(ProductReviewId.New(), product.Id, "author-2",
            ProductReviewRating.From(4), ProductReviewComment.From(null));
        product.AddReview(firstReview);
        product.AddReview(secondReview);

        IAuditableEntity[] entities = [product, first, second, firstImage, secondImage, firstReview, secondReview, brand, parent, category];
        foreach (var entity in entities)
        {
            entity.SetCreatedBy("creator");
            if (entity.UpdatedAt.HasValue) entity.SetUpdatedBy("editor");
        }

        return product;
    }

    internal static Task<Product> LoadAggregateAsync(CatalogDbContext context, ProductId id) =>
        context.Products
            .Include(product => product.Variants).ThenInclude(variant => variant.VariantImages)
            .Include(product => product.Images)
            .Include(product => product.Reviews)
            .Include(product => product.Brand)
            .Include(product => product.Category).ThenInclude(category => category!.ParentCategory)
            .AsSplitQuery()
            .SingleAsync(product => product.Id == id);
}
