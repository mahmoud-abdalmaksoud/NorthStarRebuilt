using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

[Collection(SqlServerHttpCollection.Name)]
public sealed class CatalogSeedEndpointTests(SqlServerHttpFixture fixture)
{
    [SqlServerFact]
    public async Task Lookup_and_review_creation_validate_persist_recalculate_and_enforce_versions()
    {
        var database = await fixture.ResetAsync();
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();

        foreach (var kind in new[] { "brands", "categories" })
        {
            using var blank = await client.PostAsJsonAsync($"/api/catalog/admin/{kind}", new { name = "   " });
            Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);
            using var oversized = await client.PostAsJsonAsync($"/api/catalog/admin/{kind}", new { name = new string('x', 201) });
            Assert.Equal(HttpStatusCode.BadRequest, oversized.StatusCode);
        }
        using var brandResponse = await client.PostAsJsonAsync("/api/catalog/admin/brands", new { name = " Nile Thread " });
        Assert.Equal(HttpStatusCode.Created, brandResponse.StatusCode);
        var brand = await brandResponse.Content.ReadFromJsonAsync<BrandLookupDto>();
        Assert.Equal("Nile Thread", brand!.Name);
        using var categoryResponse = await client.PostAsJsonAsync("/api/catalog/admin/categories", new { name = " Shirts " });
        Assert.Equal(HttpStatusCode.Created, categoryResponse.StatusCode);
        var category = await categoryResponse.Content.ReadFromJsonAsync<CategoryLookupDto>();
        Assert.Equal("Shirts", category!.Name);
        Assert.Null(category.ParentCategoryId);

        using var productResponse = await client.PostAsJsonAsync("/api/catalog/admin/products",
            new { name = "Demo Shirt", sku = "SEED-TEST-SHIRT", basePrice = 599m, brandId = brand.Id, categoryId = category.Id });
        Assert.Equal(HttpStatusCode.Created, productResponse.StatusCode);
        var product = (await productResponse.Content.ReadFromJsonAsync<ProductMutationResult>())!;
        var path = $"/api/catalog/admin/products/{product.ProductId}";
        var version = product.Version;

        using (var missingVersion = await client.PostAsJsonAsync(path + "/reviews", new { userId = "demo", rating = 5 }))
            Assert.Equal((HttpStatusCode)428, missingVersion.StatusCode);
        foreach (var body in new object[] {
            new { userId = " ", rating = 5, comment = "Good" },
            new { userId = "demo", rating = 0, comment = "Bad" },
            new { userId = "demo", rating = 6, comment = "Good" },
            new { userId = "demo", rating = 3, comment = new string('x', 501) }
        })
        {
            using var invalid = await Review(client, path, version, body);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        foreach (var rating in new[] { 5, 1 })
        {
            using var response = await Review(client, path, version,
                new { userId = $"seed-demo-{rating}", rating, comment = "Synthetic review" });
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var receipt = (await response.Content.ReadFromJsonAsync<ProductMutationResult>())!;
            Assert.NotNull(receipt.ResourceId);
            Assert.NotEqual(version, receipt.Version);
            Assert.Equal('"' + receipt.Version + '"', response.Headers.ETag!.ToString());
            version = receipt.Version;
        }
        using (var stale = await Review(client, path, product.Version, new { userId = "stale", rating = 4 }))
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using (var missing = await Review(client, $"/api/catalog/admin/products/{Guid.NewGuid()}", version, new { userId = "missing", rating = 4 }))
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        var details = (await client.GetFromJsonAsync<ProductDetailsDto>(path))!;
        Assert.Equal(2, details.ReviewCount);
        Assert.Equal(3m, details.AverageRating);
        Assert.Equal(version, details.Version);
        var publicReviews = (await client.GetFromJsonAsync<ProductReviewsDto>($"/api/catalog/products/{product.ProductId}/reviews"))!;
        Assert.All(publicReviews.Reviews.Items, review => Assert.Null(review.UserId));
        await using var verification = database.CreateContext();
        Assert.Equal(1, await verification.Brands.CountAsync());
        Assert.Equal(1, await verification.Categories.CountAsync());
        Assert.Equal(2, await verification.ProductReviews.CountAsync());
    }

    private static async Task<HttpResponseMessage> Review(HttpClient client, string path, string version, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path + "/reviews");
        request.Headers.TryAddWithoutValidation("If-Match", '"' + version + '"');
        request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }
}
