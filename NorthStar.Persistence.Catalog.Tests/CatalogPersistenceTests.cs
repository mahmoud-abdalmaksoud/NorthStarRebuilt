using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

public sealed class CatalogPersistenceTests
{
    [SqlServerFact]
    public async Task Aggregate_round_trip_preserves_values_shared_images_and_audit_metadata()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var original = CatalogTestData.CreateAggregate();
        await using (var write = database.CreateContext())
        {
            write.Products.Add(original);
            await write.SaveChangesAsync();
        }

        await using var read = database.CreateContext();
        var restored = await CatalogTestData.LoadAggregateAsync(read, original.Id);

        Assert.Equal(original.Name, restored.Name);
        Assert.Equal(original.Description, restored.Description);
        Assert.Equal(original.SKU, restored.SKU);
        Assert.Equal(original.BasePrice, restored.BasePrice);
        Assert.Equal(original.DiscountPrice, restored.DiscountPrice);
        Assert.Equal(original.AverageRating, restored.AverageRating);
        Assert.False(restored.IsActive);
        Assert.True(restored.IsFeatured);
        Assert.Equal(original.Brand!.Name, restored.Brand!.Name);
        Assert.Equal(original.Category!.Name, restored.Category!.Name);
        Assert.Equal(original.Category.ParentCategoryId, restored.Category.ParentCategoryId);
        Assert.Equal(original.Category.ParentCategory!.Name, restored.Category.ParentCategory!.Name);
        AssertAudit(original, restored);
        AssertAudit(original.Brand, restored.Brand);
        AssertAudit(original.Category, restored.Category);
        AssertAudit(original.Category.ParentCategory, restored.Category.ParentCategory);

        Assert.Equal(2, restored.Variants.Count);
        Assert.Equal(2, restored.Images.Count);
        Assert.Equal(2, restored.Reviews.Count);
        foreach (var variant in restored.Variants)
        {
            var source = original.Variants.Single(item => item.Id == variant.Id);
            Assert.Equal(source.ProductId, variant.ProductId);
            Assert.Equal(source.Size, variant.Size);
            Assert.Equal(source.Color, variant.Color);
            Assert.Equal(source.VariantSKU, variant.VariantSKU);
            Assert.Equal(source.StockQuantity, variant.StockQuantity);
            Assert.Equal(source.PriceOverride, variant.PriceOverride);
            AssertAudit(source, variant);
            var image = Assert.Single(variant.VariantImages);
            Assert.Same(restored.Images.Single(item => item.Id == image.Id), image);
        }

        Assert.Same(restored.Variants.First().VariantImages.Single(), restored.Variants.Last().VariantImages.Single());
        foreach (var image in restored.Images)
        {
            var source = original.Images.Single(item => item.Id == image.Id);
            Assert.Equal(source.ImageUrl, image.ImageUrl);
            Assert.Equal(source.SortOrder, image.SortOrder);
            Assert.Equal(source.IsMain, image.IsMain);
            AssertAudit(source, image);
        }

        foreach (var review in restored.Reviews)
        {
            var source = original.Reviews.Single(item => item.Id == review.Id);
            Assert.Equal(source.UserId, review.UserId);
            Assert.Equal(source.RatingValue, review.RatingValue);
            Assert.Equal(source.Comment, review.Comment);
            AssertAudit(source, review);
        }
    }

    [SqlServerFact]
    public async Task Nullable_and_empty_values_round_trip_without_automatic_audit_stamping()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = Product.Create(ProductId.New(), ProductName.From("Product"), default,
            ProductPrice.From(0), ProductSku.From("EMPTY"));
        var variant = ProductVariant.Create(ProductVariantId.New(), product.Id, ProductVariantSize.From("One size"),
            ProductVariantColor.From("Black"), ProductVariantSku.From("EMPTY-VARIANT"), default);
        product.AddVariant(variant);
        product.AddReview(ProductReview.Create(ProductReviewId.New(), product.Id, "author", ProductReviewRating.From(1), default));
        await using (var write = database.CreateContext())
        {
            write.Add(product);
            await write.SaveChangesAsync();
        }

        await using var read = database.CreateContext();
        var restored = await CatalogTestData.LoadAggregateAsync(read, product.Id);
        Assert.Null(restored.Brand);
        Assert.Null(restored.Category);
        Assert.Null(restored.DiscountPrice);
        Assert.Null(restored.CreatedBy);
        Assert.Null(restored.UpdatedBy);
        Assert.Equal(string.Empty, restored.Description.Value);
        Assert.Equal(string.Empty, Assert.Single(restored.Reviews).Comment.Value);
        Assert.Null(Assert.Single(restored.Variants).PriceOverride);
        Assert.Equal(0, Assert.Single(restored.Variants).StockQuantity.Value);
        Assert.Null(Assert.Single(restored.Variants).UpdatedAt);
        Assert.Equal(product.Id, (await read.Products.SingleAsync(item => item.SKU == ProductSku.From("EMPTY"))).Id);
    }

    [SqlServerFact]
    public async Task Optional_product_references_can_be_cleared_without_deleting_catalog_entities()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
        product.AssignBrand(null);
        product.AssignCategory(null);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var restored = await context.Products.Include(item => item.Brand).Include(item => item.Category)
            .SingleAsync(item => item.Id == product.Id);
        Assert.Null(restored.Brand);
        Assert.Null(restored.Category);
        Assert.Null(context.Entry(restored).Property<BrandId?>("BrandId").CurrentValue);
        Assert.Null(context.Entry(restored).Property<CategoryId?>("CategoryId").CurrentValue);
        Assert.Equal(1, await context.Brands.CountAsync());
        Assert.Equal(2, await context.Categories.CountAsync());
    }

    [SqlServerFact]
    public async Task Category_parent_can_be_moved_and_cleared_without_touching_ancestors()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var originalParent = Category.Create(CategoryId.New(), CategoryName.From("Clothing"));
        var newParent = Category.Create(CategoryId.New(), CategoryName.From("Sale"));
        var child = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), originalParent);
        await using var context = database.CreateContext();
        context.AddRange(child, newParent);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var restored = await context.Categories.Include(item => item.ParentCategory).SingleAsync(item => item.Id == child.Id);
        var target = await context.Categories.SingleAsync(item => item.Id == newParent.Id);
        restored.SetParentCategory(target);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        restored = await context.Categories.Include(item => item.ParentCategory).SingleAsync(item => item.Id == child.Id);
        Assert.Equal(newParent.Id, restored.ParentCategoryId);
        Assert.Equal("Sale", restored.ParentCategory!.Name.Value);
        restored.SetParentCategory(null);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        restored = await context.Categories.Include(item => item.ParentCategory).SingleAsync(item => item.Id == child.Id);
        Assert.Null(restored.ParentCategoryId);
        Assert.Null(restored.ParentCategory);
        Assert.Null((await context.Categories.SingleAsync(item => item.Id == originalParent.Id)).UpdatedAt);
        Assert.Null((await context.Categories.SingleAsync(item => item.Id == newParent.Id)).UpdatedAt);
    }

    [SqlServerFact]
    public async Task Reloaded_aggregate_can_update_values_add_children_and_change_primary_image()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var restored = await CatalogTestData.LoadAggregateAsync(context, product.Id);
        var variant = restored.Variants.First();
        var review = restored.Reviews.Single(item => item.RatingValue.Value == 5);
        var primaryId = restored.Images.Single(image => !image.IsMain).Id;
        var newVariant = CatalogTestData.CreateVariant(restored, "NEW-VARIANT", 130m);
        restored.AddVariant(newVariant);
        restored.ChangeName(ProductName.From("Updated jacket"));
        restored.ChangeVariantDetails(variant.Id, ProductVariantSize.From("XL"),
            ProductVariantColor.From("Red"), variant.VariantSKU, ProductPrice.From(125m));
        restored.RestockVariant(variant.Id, 5);
        restored.ReduceVariantStock(variant.Id, 3);
        restored.ChangeReviewContent(review.Id, ProductReviewRating.From(3), ProductReviewComment.From("Changed"));
        restored.SetPrimaryImage(primaryId);
        restored.SetDiscountPrice(null);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        restored = await CatalogTestData.LoadAggregateAsync(context, product.Id);
        Assert.Equal("Updated jacket", restored.Name.Value);
        Assert.Null(restored.DiscountPrice);
        Assert.Equal(3, restored.Variants.Count);
        Assert.Contains(restored.Variants, item => item.Id == newVariant.Id);
        var updatedVariant = restored.Variants.Single(item => item.Id == variant.Id);
        Assert.Equal("XL", updatedVariant.Size.Value);
        Assert.Equal("Red", updatedVariant.Color.Value);
        Assert.Equal(125m, updatedVariant.PriceOverride!.Value.Value);
        Assert.Equal(12, updatedVariant.StockQuantity.Value);
        Assert.Equal(3.5m, restored.AverageRating.Value);
        Assert.Equal(primaryId, Assert.Single(restored.Images, image => image.IsMain).Id);
    }

    [SqlServerFact]
    public async Task Domain_child_removal_deletes_orphans_and_shared_image_links()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var restored = await CatalogTestData.LoadAggregateAsync(context, product.Id);
        var variant = restored.Variants.First();
        var imageId = variant.VariantImages.Single().Id;
        var review = restored.Reviews.First();
        var remainingRating = restored.Reviews.Single(item => item.Id != review.Id).RatingValue.Value;
        restored.RemoveVariant(variant.Id);
        restored.RemoveImage(imageId);
        restored.RemoveReview(review.Id);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        restored = await CatalogTestData.LoadAggregateAsync(context, product.Id);
        Assert.Single(restored.Variants);
        Assert.Empty(Assert.Single(restored.Variants).VariantImages);
        Assert.True(Assert.Single(restored.Images).IsMain);
        Assert.Single(restored.Reviews);
        Assert.Equal(remainingRating, restored.AverageRating.Value);
        Assert.False(await context.ProductVariants.AnyAsync(item => item.Id == variant.Id));
        Assert.False(await context.ProductImages.AnyAsync(item => item.Id == imageId));
        Assert.False(await context.ProductReviews.AnyAsync(item => item.Id == review.Id));
        Assert.Empty(await context.Set<Dictionary<string, object>>("ProductVariantImages").ToListAsync());
    }

    [SqlServerFact]
    public async Task Physical_product_deletion_is_rejected_and_keeps_children_and_join_rows()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        context.Remove(await context.Products.SingleAsync(item => item.Id == product.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        context.ChangeTracker.Clear();

        Assert.True(await context.Products.AnyAsync());
        Assert.Equal(2, await context.ProductVariants.CountAsync());
        Assert.Equal(2, await context.ProductImages.CountAsync());
        Assert.Equal(2, await context.ProductReviews.CountAsync());
        Assert.Equal(2, await context.Set<Dictionary<string, object>>("ProductVariantImages").CountAsync());
        Assert.Equal(1, await context.Brands.CountAsync());
        Assert.Equal(2, await context.Categories.CountAsync());
    }

    [SqlServerFact]
    public async Task Referenced_brand_category_and_parent_deletion_is_rejected_without_nulling_references()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var product = CatalogTestData.CreateAggregate();
        await using var context = database.CreateContext();
        context.Add(product);
        await context.SaveChangesAsync();
        context.ChangeTracker.Clear();

        var restored = await CatalogTestData.LoadAggregateAsync(context, product.Id);
        foreach (var referenced in new object[] { restored.Brand!, restored.Category!, restored.Category!.ParentCategory! })
        {
            context.Remove(referenced);
            await AssertDatabaseViolationAsync(() => context.SaveChangesAsync(), 547);
            context.Entry(referenced).State = EntityState.Unchanged;
            Assert.Equal(product.Brand!.Id, context.Entry(restored).Property<BrandId?>("BrandId").CurrentValue);
            Assert.Equal(product.Category!.Id, context.Entry(restored).Property<CategoryId?>("CategoryId").CurrentValue);
            Assert.Equal(product.Category.ParentCategoryId, restored.Category.ParentCategoryId);
        }
    }

    [SqlServerFact]
    public async Task Product_skus_are_globally_unique()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        context.AddRange(CatalogTestData.CreateProduct("SAME"), CatalogTestData.CreateProduct(" same "));
        await AssertDatabaseViolationAsync(() => context.SaveChangesAsync(), 2601, 2627);
    }

    [SqlServerFact]
    public async Task Variant_skus_are_globally_unique_across_products()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var first = CatalogTestData.CreateProduct("FIRST");
        var second = CatalogTestData.CreateProduct("SECOND");
        first.AddVariant(CatalogTestData.CreateVariant(first, "SAME"));
        second.AddVariant(CatalogTestData.CreateVariant(second, "same"));
        context.AddRange(first, second);
        await AssertDatabaseViolationAsync(() => context.SaveChangesAsync(), 2601, 2627);
    }

    [SqlServerFact]
    public async Task Product_and_variant_skus_have_separate_global_namespaces()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var first = CatalogTestData.CreateProduct("SHARED");
        var second = CatalogTestData.CreateProduct("SECOND");
        second.AddVariant(CatalogTestData.CreateVariant(second, "SHARED"));
        context.AddRange(first, second);
        await context.SaveChangesAsync();
        Assert.Equal(2, await context.Products.CountAsync());
        Assert.Equal(1, await context.ProductVariants.CountAsync());
    }

    [SqlServerFact]
    public async Task Join_foreign_keys_reject_images_from_another_product()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        var first = CatalogTestData.CreateProduct("FIRST");
        var variant = CatalogTestData.CreateVariant(first);
        first.AddVariant(variant);
        var second = CatalogTestData.CreateProduct("SECOND");
        var foreignImage = CatalogTestData.CreateImage(second);
        second.AddImage(foreignImage);
        context.AddRange(first, second);
        await context.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlRawAsync(
            "INSERT INTO [ProductVariantImages] ([ProductId], [ProductVariantId], [ProductImageId]) VALUES ({0}, {1}, {2})",
            first.Id.Value, variant.Id.Value, foreignImage.Id.Value));
        Assert.Equal(547, exception.Number);
    }

    [SqlServerTheory]
    [InlineData("UPDATE [Products] SET [BasePrice] = -1")]
    [InlineData("UPDATE [Products] SET [DiscountPrice] = -1")]
    [InlineData("UPDATE [Products] SET [DiscountPrice] = [BasePrice] + 1")]
    [InlineData("UPDATE [Products] SET [AverageRating] = 6")]
    [InlineData("UPDATE [ProductVariants] SET [StockQuantity] = -1")]
    [InlineData("UPDATE [ProductVariants] SET [PriceOverride] = -1")]
    [InlineData("UPDATE [ProductImages] SET [SortOrder] = -1")]
    [InlineData("UPDATE [ProductReviews] SET [RatingValue] = 0")]
    [InlineData("UPDATE [ProductReviews] SET [RatingValue] = 6")]
    [InlineData("UPDATE [Categories] SET [ParentCategoryId] = [Id]")]
    public async Task Database_checks_reject_invalid_data_even_when_domain_factories_are_bypassed(string sql)
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using var context = database.CreateContext();
        context.Add(CatalogTestData.CreateAggregate());
        await context.SaveChangesAsync();

        var exception = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlRawAsync(sql));
        Assert.Equal(547, exception.Number);
    }

    private static void AssertAudit(IAuditableEntity expected, IAuditableEntity actual)
    {
        Assert.Equal(expected.CreatedAt, actual.CreatedAt);
        Assert.Equal(expected.UpdatedAt, actual.UpdatedAt);
        Assert.Equal(expected.CreatedBy, actual.CreatedBy);
        Assert.Equal(expected.UpdatedBy, actual.UpdatedBy);
        Assert.Equal(DateTimeKind.Utc, actual.CreatedAt.Kind);
        if (actual.UpdatedAt.HasValue) Assert.Equal(DateTimeKind.Utc, actual.UpdatedAt.Value.Kind);
    }

    private static async Task AssertDatabaseViolationAsync(Func<Task> action, params int[] expectedNumbers)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(action);
        var sqlException = Assert.IsType<SqlException>(exception.InnerException);
        Assert.Contains(sqlException.Number, expectedNumbers);
    }
}
