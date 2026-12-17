using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

[CollectionDefinition(Name)]
public sealed class SqlServerHttpCollection : ICollectionFixture<SqlServerHttpFixture>
{
    public const string Name = "SqlServerHttp";
}

public sealed class SqlServerHttpFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private CatalogApiFactory? _factory;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal CatalogApiFactory Factory =>
        _factory ?? throw new InvalidOperationException("SQL Server API factory is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync();
        _factory = new CatalogApiFactory(_database.ConnectionString, relaxRateLimiting: true);
    }

    internal async Task<SqlServerTestDatabase> ResetAsync()
    {
        await Database.ResetDataAsync();
        if (Factory.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            memoryCache.Clear();
        return Database;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

[Collection(SqlServerHttpCollection.Name)]
public sealed class SqlServerHttpTests(SqlServerHttpFixture fixture)
{
    private const string Admin = "/api/catalog/admin/products";

    [SqlServerFact]
    public async Task Http_mutations_persist_aggregates_enforce_versions_and_preserve_deleted_visibility()
    {
        var database = await fixture.ResetAsync();
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var created = await client.PostAsJsonAsync(Admin, new { name = "Jacket", sku = "HTTP-JACKET", basePrice = 100m });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var receipt = await Receipt(created);
        var path = $"{Admin}/{receipt.ProductId}";
        Assert.EndsWith(path, created.Headers.Location!.ToString());
        var version = created.Headers.ETag!.ToString();

        using (var details = await client.GetAsync(path))
        {
            Assert.Equal(version, details.Headers.ETag!.ToString());
            var product = await details.Content.ReadFromJsonAsync<ProductDetailsDto>();
            Assert.NotNull(product);
            Assert.Equal(DateTimeKind.Utc, product.CreatedAt.Kind);
            Assert.Null(product.UpdatedAt);
            Assert.Null(product.DiscountPrice);
        }
        using (var invalid = await client.PostAsJsonAsync(Admin, new { name = "Bad", sku = "INVALID", basePrice = -1m }))
            await HttpContractTests.AssertProblem(invalid, 400);
        using (var duplicate = await client.PostAsJsonAsync(Admin, new { name = "Other", sku = "HTTP-JACKET", basePrice = 100m }))
            await HttpContractTests.AssertProblem(duplicate, 409);

        var oldVersion = version;
        using (var update = await Send(client, HttpMethod.Put, path, version,
            new { name = "Updated", description = "Windproof", sku = "HTTP-JACKET", basePrice = 110m, isFeatured = true,
                productId = Guid.NewGuid(), expectedVersion = "ignored" }))
        {
            receipt = await Receipt(update);
            Assert.Equal(path, $"{Admin}/{receipt.ProductId}"); // Route identity and header version remain authoritative.
            version = update.Headers.ETag!.ToString();
            Assert.NotEqual(oldVersion, version);
        }
        using (var stale = await Send(client, HttpMethod.Put, path + "/status", oldVersion, new { isActive = false }))
            await HttpContractTests.AssertProblem(stale, 412);

        Guid firstVariant;
        using (var add = await Send(client, HttpMethod.Post, path + "/variants", version,
            new { size = "L", color = "Blue", variantSKU = "HTTP-L", stockQuantity = 10 }))
        {
            firstVariant = (await Receipt(add)).ResourceId!.Value;
            version = add.Headers.ETag!.ToString();
        }
        Guid secondVariant;
        using (var add = await Send(client, HttpMethod.Post, path + "/variants", version,
            new { size = "XL", color = "Red", variantSKU = "HTTP-XL" }))
        {
            secondVariant = (await Receipt(add)).ResourceId!.Value;
            version = add.Headers.ETag!.ToString();
        }
        Guid imageId;
        using (var add = await Send(client, HttpMethod.Post, path + "/images", version,
            new { imageUrl = "https://example.com/jacket.jpg", makePrimary = true }))
        {
            imageId = (await Receipt(add)).ResourceId!.Value;
            version = add.Headers.ETag!.ToString();
        }
        foreach (var variantId in new[] { firstVariant, secondVariant })
        {
            using var assign = await Send(client, HttpMethod.Put, $"{path}/variants/{variantId}/images/{imageId}", version);
            await Receipt(assign);
            version = assign.Headers.ETag!.ToString();
        }
        using (var restock = await Send(client, HttpMethod.Post, $"{path}/variants/{firstVariant}/stock/restock", version, new { quantity = 5 }))
        {
            await Receipt(restock);
            version = restock.Headers.ETag!.ToString();
        }
        using (var reduce = await Send(client, HttpMethod.Post, $"{path}/variants/{firstVariant}/stock/reduce", version, new { quantity = 3 }))
        {
            await Receipt(reduce);
            version = reduce.Headers.ETag!.ToString();
        }
        using (var insufficient = await Send(client, HttpMethod.Post, $"{path}/variants/{firstVariant}/stock/reduce", version, new { quantity = 999 }))
            await HttpContractTests.AssertProblem(insufficient, 409);
        var aggregate = await client.GetFromJsonAsync<ProductDetailsDto>(path);
        Assert.Equal(12, aggregate!.Variants.Single(item => item.Id == firstVariant).StockQuantity);
        Assert.All(aggregate.Variants, item => Assert.Equal(imageId, Assert.Single(item.ImageIds)));
        Assert.Equal(version, "\"" + aggregate.Version + "\""); // Failed mutation rolled back without advancing the version.

        using (var status = await Send(client, HttpMethod.Put, $"{path}/variants/{secondVariant}/status", version, new { isActive = false }))
        {
            await Receipt(status);
            version = status.Headers.ETag!.ToString();
        }
        var normal = await client.GetFromJsonAsync<ProductDetailsDto>($"/api/catalog/products/{receipt.ProductId}");
        Assert.Single(normal!.Variants);
        Assert.Equal(2, (await client.GetFromJsonAsync<ProductDetailsDto>(path))!.Variants.Count);

        using (var remove = await Send(client, HttpMethod.Delete, $"{path}/images/{imageId}", version))
        {
            await Receipt(remove);
            version = remove.Headers.ETag!.ToString();
        }
        aggregate = await client.GetFromJsonAsync<ProductDetailsDto>(path);
        Assert.Empty(aggregate!.Images);
        Assert.All(aggregate.Variants, item => Assert.Empty(item.ImageIds));
        using (var remove = await Send(client, HttpMethod.Delete, $"{path}/variants/{secondVariant}", version))
        {
            await Receipt(remove);
            version = remove.Headers.ETag!.ToString();
        }

        using (var deleted = await Send(client, HttpMethod.Delete, path, version))
        {
            await Receipt(deleted);
            version = deleted.Headers.ETag!.ToString();
        }
        using (var normalDeleted = await client.GetAsync($"/api/catalog/products/{receipt.ProductId}"))
            await HttpContractTests.AssertProblem(normalDeleted, 404);
        using (var adminDeleted = await client.GetAsync(path))
            await HttpContractTests.AssertProblem(adminDeleted, 404);
        var deletedPath = $"{Admin}/deleted/{receipt.ProductId}";
        using (var deleted = await client.GetAsync(deletedPath))
        {
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
            Assert.Equal(version, deleted.Headers.ETag!.ToString());
        }
        Assert.Single((await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>(Admin + "/deleted"))!.Items);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>(Admin))!.Items);
        using (var reservedSku = await client.PostAsJsonAsync(Admin, new { name = "Other", sku = "HTTP-JACKET", basePrice = 100m }))
            await HttpContractTests.AssertProblem(reservedSku, 409);

        using (var restore = await Send(client, HttpMethod.Post, deletedPath + "/restore", version))
        {
            await Receipt(restore);
            version = restore.Headers.ETag!.ToString();
        }
        Assert.False((await client.GetFromJsonAsync<ProductDetailsDto>(path))!.IsActive);
        using (var inactiveBrowse = await client.GetAsync($"/api/catalog/products/{receipt.ProductId}"))
            await HttpContractTests.AssertProblem(inactiveBrowse, 404);
        Assert.Empty((await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>("/api/catalog/products"))!.Items);
        using (var activate = await Send(client, HttpMethod.Put, path + "/status", version, new { isActive = true }))
            await Receipt(activate);
        Assert.Single((await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>("/api/catalog/products"))!.Items);

        await using var context = database.CreateContext();
        var persisted = await context.Products.Include(product => product.Variants).SingleAsync();
        Assert.Null(persisted.CreatedBy);
        Assert.Null(persisted.UpdatedBy);
        Assert.Null(persisted.DeletedBy);
        Assert.Null(persisted.DeletedAt);
        Assert.Equal(DateTimeKind.Utc, persisted.CreatedAt.Kind);
        Assert.Equal(DateTimeKind.Utc, persisted.UpdatedAt!.Value.Kind);
        Assert.Single(persisted.Variants);
    }

    [SqlServerFact]
    public async Task Http_reads_validate_and_page_in_sql_and_review_moderation_uses_root_version()
    {
        var database = await fixture.ResetAsync();
        var parent = Category.Create(CategoryId.New(), CategoryName.From("Clothing"));
        var category = Category.Create(CategoryId.New(), CategoryName.From("Jackets"), parent);
        var brand = Brand.Create(BrandId.New(), BrandName.From("North Star"));
        var product = Product.Create(ProductId.New(), ProductName.From("Jacket Blue"), ProductDescription.From("Detailed description"),
            ProductPrice.From(100), ProductSku.From("BLUE"));
        product.AssignBrand(brand);
        product.AssignCategory(category);
        product.SetDiscountPrice(ProductPrice.From(85));
        var nonMainImage = ProductImage.Create(ProductImageId.New(), product.Id,
            ProductImageUrl.From("https://example.com/blue-alt.jpg"), sortOrder: 0);
        var mainImage = ProductImage.Create(ProductImageId.New(), product.Id,
            ProductImageUrl.From("https://example.com/blue-main.jpg"), sortOrder: 1);
        product.AddImage(nonMainImage);
        product.AddImage(mainImage, makePrimary: true);
        product.AddVariant(ProductVariant.Create(ProductVariantId.New(), product.Id,
            ProductVariantSize.From("M"), ProductVariantColor.From("Blue"), ProductVariantSku.From("BLUE-M"),
            ProductVariantStockQuantity.From(3), ProductPrice.From(95)));
        var review = ProductReview.Create(ProductReviewId.New(), product.Id, "private-review-author",
            ProductReviewRating.From(5), ProductReviewComment.From("Great"));
        product.AddReview(review);
        var other = Product.Create(ProductId.New(), ProductName.From("Crimson Jacket"), ProductDescription.From(""),
            ProductPrice.From(120), ProductSku.From("RED"));
        other.AddVariant(ProductVariant.Create(ProductVariantId.New(), other.Id,
            ProductVariantSize.From("S"), ProductVariantColor.From("Red"), ProductVariantSku.From("RED-S"),
            ProductVariantStockQuantity.From(0), null));
        await using (var context = database.CreateContext())
        {
            context.Products.AddRange(product, other);
            await context.SaveChangesAsync();
        }

        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        var page = await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>("/api/catalog/products?search=jacket&pageSize=1&sort=name&descending=false");
        Assert.Equal(2, page!.TotalCount);
        var firstSummary = Assert.Single(page.Items);
        Assert.Equal("Jacket Blue", firstSummary.Name);
        Assert.Equal("https://example.com/blue-main.jpg", firstSummary.MainImageUrl);
        Assert.True(firstSummary.IsInStock);
        Assert.Equal(100m, firstSummary.BasePrice);
        Assert.Equal(85m, firstSummary.DiscountPrice);

        // Verify listing JSON exposes lightweight card fields without images/variants/description collections.
        var listingJson = await client.GetFromJsonAsync<JsonElement>("/api/catalog/products?sort=name&descending=false");
        var listingItems = listingJson.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(2, listingItems.Length);
        Assert.Equal("https://example.com/blue-main.jpg", listingItems[1].GetProperty("mainImageUrl").GetString());
        Assert.True(listingItems[1].GetProperty("isInStock").GetBoolean());
        Assert.Equal(JsonValueKind.Null, listingItems[0].GetProperty("mainImageUrl").ValueKind);
        Assert.False(listingItems[0].GetProperty("isInStock").GetBoolean());
        Assert.False(listingItems[1].TryGetProperty("images", out _));
        Assert.False(listingItems[1].TryGetProperty("variants", out _));
        Assert.False(listingItems[1].TryGetProperty("description", out _));

        // Product details endpoint still returns full product details, all images, and variants.
        var publicDetails = await client.GetFromJsonAsync<ProductDetailsDto>($"/api/catalog/products/{product.Id.Value}");
        Assert.NotNull(publicDetails);
        Assert.Equal("Detailed description", publicDetails.Description);
        Assert.Equal(2, publicDetails.Images.Count);
        Assert.Single(publicDetails.Variants);
        Assert.Equal(95m, publicDetails.Variants[0].PriceOverride);
        var filtered = await client.GetFromJsonAsync<PagedResult<ProductSummaryDto>>($"/api/catalog/products?brandId={brand.Id.Value}&categoryId={category.Id.Value}");
        Assert.Equal(product.Id.Value, Assert.Single(filtered!.Items).Id);
        var brands = await client.GetFromJsonAsync<BrandLookupDto[]>("/api/catalog/brands");
        Assert.Equal(brand.Id.Value, Assert.Single(brands!).Id);
        var categories = await client.GetFromJsonAsync<CategoryLookupDto[]>("/api/catalog/categories");
        Assert.Equal(parent.Id.Value, categories!.Single(item => item.Id == category.Id.Value).ParentCategoryId);
        using (var invalidPage = await client.GetAsync("/api/catalog/products?page=0"))
            await HttpContractTests.AssertProblem(invalidPage, 400);
        using (var invalidSize = await client.GetAsync("/api/catalog/products?pageSize=101"))
            await HttpContractTests.AssertProblem(invalidSize, 400);

        var reviews = await client.GetFromJsonAsync<ProductReviewsDto>($"/api/catalog/products/{product.Id.Value}/reviews");
        Assert.Null(Assert.Single(reviews!.Reviews.Items).UserId);
        var adminReviews = await client.GetFromJsonAsync<ProductReviewsDto>($"{Admin}/{product.Id.Value}/reviews");
        Assert.Equal("private-review-author", Assert.Single(adminReviews!.Reviews.Items).UserId);
        using var moderation = await Send(client, HttpMethod.Delete,
            $"{Admin}/{product.Id.Value}/reviews/{review.Id.Value}", "\"" + adminReviews.Version + "\"");
        await Receipt(moderation);
        var details = await client.GetFromJsonAsync<ProductDetailsDto>($"{Admin}/{product.Id.Value}");
        Assert.Equal(0, details!.ReviewCount);
        Assert.Equal(0, details.AverageRating);
        Assert.NotEqual(adminReviews.Version, details.Version);
        await using var verification = database.CreateContext();
        Assert.Empty(await verification.ProductReviews.ToListAsync());
    }

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string path, string version, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("If-Match", version);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static async Task<ProductMutationResult> Receipt(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var result = await response.Content.ReadFromJsonAsync<ProductMutationResult>();
        Assert.NotNull(result);
        Assert.Equal("\"" + result.Version + "\"", response.Headers.ETag!.ToString());
        return result;
    }
}

