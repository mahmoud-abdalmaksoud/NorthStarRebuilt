using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.Common;
using NorthStar.Domain.Products.ValueObjects;
using Xunit;

namespace NorthStar.Persistence.Catalog.Tests;

public sealed class CatalogModelTests
{
    private static readonly Type[] DomainTypes =
    [
        typeof(Product), typeof(ProductVariant), typeof(ProductImage),
        typeof(ProductReview), typeof(Brand), typeof(Category)
    ];

    [Fact]
    public void Model_maps_domain_entities_join_table_and_read_only_sources_separately()
    {
        using var context = CreateContext();
        var entities = context.Model.GetEntityTypes().ToArray();
        Assert.Equal(8, entities.Count(entity => entity.FindPrimaryKey() is not null));
        var readSources = entities.Where(entity => entity.FindPrimaryKey() is null).ToArray();
        Assert.Equal(new[] { "Brands", "Categories", "ProductImages", "ProductReviews", "ProductVariantImages", "ProductVariants", "Products" }.Order(),
            readSources.Select(entity => entity.GetViewName()).Order());
        Assert.All(readSources, entity => Assert.Null(entity.GetTableName()));

        foreach (var type in DomainTypes)
        {
            var entity = context.Model.FindEntityType(type)!;
            Assert.Null(entity.BaseType);
            Assert.Null(entity.FindDiscriminatorProperty());
            Assert.Equal(type.Name == nameof(Category) ? "Categories" : type.Name + "s", entity.GetTableName());
            var id = Assert.Single(entity.FindPrimaryKey()!.Properties);
            Assert.Equal("Id", id.Name);
            Assert.Equal(typeof(Guid), id.GetValueConverter()!.ProviderClrType);
            Assert.Equal(ValueGenerated.Never, id.ValueGenerated);
        }
    }

    [Fact]
    public void Inherited_audit_fields_preserve_nullability_and_utc_kind()
    {
        using var context = CreateContext();
        var unspecified = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);

        foreach (var type in DomainTypes)
        {
            var entity = context.Model.FindEntityType(type)!;
            Assert.False(entity.FindProperty(nameof(IAuditableEntity.CreatedAt))!.IsNullable);
            foreach (var name in new[] { "UpdatedAt", "CreatedBy", "UpdatedBy" })
            {
                Assert.True(entity.FindProperty(name)!.IsNullable);
            }

            foreach (var name in new[] { "CreatedAt", "UpdatedAt" })
            {
                var property = entity.FindProperty(name)!;
                var restored = Assert.IsType<DateTime>(property.GetValueConverter()!.ConvertFromProvider(unspecified));
                Assert.Equal(unspecified.Ticks, restored.Ticks);
                Assert.Equal(DateTimeKind.Utc, restored.Kind);
                Assert.Equal(ValueGenerated.Never, property.ValueGenerated);
            }
        }
    }

    [Fact]
    public void Optional_prices_use_scalar_converters_with_explicit_precision()
    {
        using var context = CreateContext();
        var product = context.Model.FindEntityType(typeof(Product))!;
        var variant = context.Model.FindEntityType(typeof(ProductVariant))!;

        foreach (var property in new[] { product.FindProperty("BasePrice")!, product.FindProperty("DiscountPrice")!,
                     variant.FindProperty("PriceOverride")! })
        {
            Assert.Equal(typeof(decimal), property.GetValueConverter()!.ProviderClrType);
            Assert.Equal(18, property.GetPrecision());
            Assert.Equal(2, property.GetScale());
        }

        Assert.True(product.FindProperty("DiscountPrice")!.IsNullable);
        Assert.True(variant.FindProperty("PriceOverride")!.IsNullable);
        Assert.False(product.FindProperty("BasePrice")!.IsNullable);
        Assert.Equal(ProductName.MaxLength, product.FindProperty("Name")!.GetMaxLength());
        Assert.Equal(ProductReviewComment.MaxLength,
            context.Model.FindEntityType(typeof(ProductReview))!.FindProperty("Comment")!.GetMaxLength());
    }

    [Fact]
    public void Category_parent_is_unidirectional_and_catalog_references_do_not_cascade_or_null()
    {
        using var context = CreateContext();
        var category = context.Model.FindEntityType(typeof(Category))!;
        var parent = category.FindNavigation("ParentCategory")!;
        Assert.Null(parent.Inverse);
        Assert.False(parent.ForeignKey.IsRequired);
        Assert.Equal(DeleteBehavior.ClientNoAction, parent.ForeignKey.DeleteBehavior);
        Assert.DoesNotContain(category.GetNavigations(), navigation => navigation.IsCollection);

        var product = context.Model.FindEntityType(typeof(Product))!;
        foreach (var name in new[] { "Brand", "Category" })
        {
            var reference = product.FindNavigation(name)!;
            Assert.Equal(DeleteBehavior.ClientNoAction, reference.ForeignKey.DeleteBehavior);
            var foreignKey = Assert.Single(reference.ForeignKey.Properties);
            Assert.True(foreignKey.IsShadowProperty());
            Assert.Equal(name + "Id", foreignKey.Name);
            Assert.Equal(typeof(Guid), foreignKey.GetValueConverter()!.ProviderClrType);
            Assert.True(foreignKey.IsNullable);
        }
    }

    [Fact]
    public void Read_only_collections_use_fields_and_shared_images_require_matching_product_ids()
    {
        using var context = CreateContext();
        var product = context.Model.FindEntityType(typeof(Product))!;
        foreach (var (property, field) in new[] { ("Variants", "_variants"), ("Images", "_images"), ("Reviews", "_reviews") })
        {
            var navigation = product.FindNavigation(property)!;
            Assert.Equal(field, navigation.FieldInfo!.Name);
            Assert.Equal(PropertyAccessMode.Field, navigation.GetPropertyAccessMode());
            Assert.Equal(DeleteBehavior.Cascade, navigation.ForeignKey.DeleteBehavior);
        }

        var variant = context.Model.FindEntityType(typeof(ProductVariant))!;
        var images = variant.FindSkipNavigation("VariantImages")!;
        Assert.Equal("_variantImages", images.FieldInfo!.Name);
        Assert.Equal(PropertyAccessMode.Field, images.GetPropertyAccessMode());
        var join = images.JoinEntityType;
        Assert.Equal("ProductVariantImages", join.GetTableName());
        Assert.Equal(new[] { "ProductId", "ProductVariantId", "ProductImageId" },
            join.FindPrimaryKey()!.Properties.Select(property => property.Name));

        foreach (var key in join.GetForeignKeys())
        {
            Assert.Equal("ProductId", key.Properties[0].Name);
            Assert.Equal(new[] { "ProductId", "Id" }, key.PrincipalKey.Properties.Select(property => property.Name));
        }

        Assert.Equal(DeleteBehavior.Cascade,
            join.GetForeignKeys().Single(key => key.PrincipalEntityType.ClrType == typeof(ProductVariant)).DeleteBehavior);
        Assert.Equal(DeleteBehavior.ClientCascade,
            join.GetForeignKeys().Single(key => key.PrincipalEntityType.ClrType == typeof(ProductImage)).DeleteBehavior);
    }

    [Fact]
    public void Sql_server_schema_contains_constraints_and_separate_global_sku_indexes()
    {
        using var context = CreateContext();
        var script = context.Database.GenerateCreateScript();
        Assert.Equal(8, System.Text.RegularExpressions.Regex.Matches(script, @"CREATE TABLE \[").Count);
        Assert.DoesNotContain("CREATE VIEW", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CREATE TABLE [ProductVariantImages]", script);
        Assert.Contains("CREATE TABLE [CatalogSearchOutboxMessages]", script);
        Assert.Contains("[Id] uniqueidentifier NOT NULL", script);
        Assert.Contains("[DiscountPrice] decimal(18,2) NULL", script);
        Assert.Contains("[AverageRating] decimal(3,2) NOT NULL", script);
        Assert.Contains("[CreatedAt] datetime2(7) NOT NULL", script);
        Assert.DoesNotContain("IDENTITY", script);
        foreach (var name in new[]
                 {
                     "CK_Products_BasePrice", "CK_Products_DiscountPrice", "CK_Products_AverageRating",
                     "CK_ProductVariants_StockQuantity", "CK_ProductVariants_PriceOverride",
                     "CK_ProductImages_SortOrder", "CK_ProductReviews_RatingValue", "CK_Categories_Parent"
                 })
        {
            Assert.Contains(name, script);
        }

        Assert.Contains("CREATE UNIQUE INDEX [IX_Products_SKU] ON [Products] ([SKU])", script);
        Assert.Contains("CREATE UNIQUE INDEX [IX_ProductVariants_VariantSKU] ON [ProductVariants] ([VariantSKU])", script);
    }

    [Fact]
    public void Registration_configures_a_scoped_sql_server_context_without_connecting()
    {
        var services = new ServiceCollection();
        Assert.Same(services, services.AddCatalogPersistence(
            "Server=unreachable.invalid;Database=Catalog;Integrated Security=True;Connect Timeout=1"));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        Assert.Same(context, scope.ServiceProvider.GetRequiredService<CatalogDbContext>());
        Assert.Equal("Microsoft.EntityFrameworkCore.SqlServer", context.Database.ProviderName);
        Assert.Equal(System.Data.ConnectionState.Closed, context.Database.GetDbConnection().State);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("not a connection string")]
    [InlineData("Server=localhost")]
    [InlineData("Database=Catalog")]
    public void Registration_rejects_invalid_connection_strings(string connectionString)
    {
        Assert.ThrowsAny<ArgumentException>(() => new ServiceCollection().AddCatalogPersistence(connectionString));
    }

    private static CatalogDbContext CreateContext() => new(
        new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer("Server=localhost;Database=NorthStarModelTests;Integrated Security=True")
            .Options);
}
