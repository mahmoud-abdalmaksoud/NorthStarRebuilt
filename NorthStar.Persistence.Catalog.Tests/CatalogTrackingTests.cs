using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

// These exercise EF change tracking without claiming a database round trip.
public sealed class CatalogTrackingTests
{
    [Fact]
    public void Shared_image_links_receive_the_same_product_id_as_both_endpoints()
    {
        using var context = CreateContext();
        var product = CatalogTestData.CreateAggregate();

        context.Add(product);
        context.ChangeTracker.DetectChanges();

        var links = context.ChangeTracker.Entries<Dictionary<string, object>>().ToArray();
        Assert.Equal(2, links.Length);
        Assert.All(links, link =>
        {
            Assert.Equal(product.Id, Assert.IsType<ProductId>(link.Entity["ProductId"]));
            Assert.IsType<ProductVariantId>(link.Entity["ProductVariantId"]);
            Assert.IsType<ProductImageId>(link.Entity["ProductImageId"]);
            Assert.Equal(EntityState.Added, link.State);
        });
    }

    [Fact]
    public void Removing_children_deletes_orphans_and_shared_image_links()
    {
        using var context = CreateContext();
        var product = CatalogTestData.CreateAggregate();
        var variant = product.Variants.First();
        var review = product.Reviews.First();
        var sharedImage = variant.VariantImages.Single();
        context.Attach(product);

        product.RemoveVariant(variant.Id);
        product.RemoveReview(review.Id);
        product.RemoveImage(sharedImage.Id);
        context.ChangeTracker.DetectChanges();

        Assert.Equal(EntityState.Deleted, context.Entry(variant).State);
        Assert.Equal(EntityState.Deleted, context.Entry(review).State);
        Assert.Equal(EntityState.Deleted, context.Entry(sharedImage).State);
        Assert.All(context.ChangeTracker.Entries<Dictionary<string, object>>(),
            link => Assert.Equal(EntityState.Deleted, link.State));
    }

    [Fact]
    public void New_child_ids_are_treated_as_insertions_and_optional_references_clear()
    {
        using var context = CreateContext();
        var product = CatalogTestData.CreateAggregate();
        context.Attach(product);
        var variant = CatalogTestData.CreateVariant(product, "NEW-VARIANT");
        product.AddVariant(variant);
        product.AssignBrand(null);
        product.AssignCategory(null);

        context.ChangeTracker.DetectChanges();

        Assert.Equal(EntityState.Added, context.Entry(variant).State);
        Assert.Null(context.Entry(product).Property<BrandId?>("BrandId").CurrentValue);
        Assert.Null(context.Entry(product).Property<CategoryId?>("CategoryId").CurrentValue);
    }

    private static CatalogDbContext CreateContext() => new(
        new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer("Server=localhost;Database=NorthStarTrackingTests;Integrated Security=True").Options);
}
