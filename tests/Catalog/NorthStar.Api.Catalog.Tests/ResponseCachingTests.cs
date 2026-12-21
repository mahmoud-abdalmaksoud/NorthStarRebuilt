using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Cart.Queries;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Application.Payments.Queries;
using NorthStar.Application.Wishlist.Queries;
using NorthStar.Domain.Payments.Enums;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class ResponseCachingSharedFixture : IAsyncLifetime
{
    internal RecordingSender Sender { get; } = new();
    internal CatalogApiFactory Factory { get; }

    public ResponseCachingSharedFixture()
    {
        Factory = new CatalogApiFactory(sender: Sender, relaxRateLimiting: true);
    }

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class ResponseCachingTests(ResponseCachingSharedFixture shared) : IClassFixture<ResponseCachingSharedFixture>
{
    private static readonly Guid SampleProductId = RecordingSender.ProductId;

    // Test 1: Cache Miss & Test 2: Cache Hit
    [Fact]
    public async Task Eligible_public_catalog_get_caches_on_miss_and_short_circuits_on_hit()
    {
        var executions = 0;
        var sender = new RecordingSender
        {
            Handler = (request, _) =>
            {
                Interlocked.Increment(ref executions);
                return Task.FromResult<object>(request switch
                {
                    BrowseProducts => Result<PagedResult<ProductSummaryDto>>.Success(
                        new([CreateSummary(SampleProductId, $"Jacket v{executions}")], 1, 20, 1)),
                    _ => throw new InvalidOperationException($"Unexpected request: {request.GetType().Name}")
                });
            }
        };

        await using var factory = new CatalogApiFactory(sender: sender);
        using var client = factory.CreateClient();

        // First request: Cache Miss
        using var miss = await client.GetAsync("/api/catalog/products");
        Assert.Equal(HttpStatusCode.OK, miss.StatusCode);
        Assert.Equal(1, executions);
        Assert.NotNull(miss.Headers.CacheControl);
        Assert.True(miss.Headers.CacheControl.Public);
        Assert.Equal(TimeSpan.FromSeconds(60), miss.Headers.CacheControl.MaxAge);
        Assert.Null(miss.Headers.Age);
        var missPayload = await miss.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
        Assert.Equal("Jacket v1", Assert.Single(missPayload!.Items).Name);

        // Second identical request: Cache Hit (underlying ISender must NOT execute again)
        using var hit = await client.GetAsync("/api/catalog/products");
        Assert.Equal(HttpStatusCode.OK, hit.StatusCode);
        Assert.Equal(1, executions);
        Assert.NotNull(hit.Headers.CacheControl);
        Assert.True(hit.Headers.CacheControl.Public);
        Assert.Equal(TimeSpan.FromSeconds(60), hit.Headers.CacheControl.MaxAge);
        Assert.NotNull(hit.Headers.Age);
        var hitPayload = await hit.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
        Assert.Equal("Jacket v1", Assert.Single(hitPayload!.Items).Name);
    }

    // Test 3: Query Parameter Variation
    [Fact]
    public async Task Query_parameters_produce_distinct_cached_responses_without_mixing()
    {
        var executionsByQuery = new Dictionary<string, int>(StringComparer.Ordinal);
        var sender = new RecordingSender
        {
            Handler = (request, _) =>
            {
                if (request is BrowseProducts browse)
                {
                    var key = $"{browse.Search.Page}|{browse.Search.PageSize}|{browse.Search.Sort}|{browse.Search.CategoryId}|{browse.Search.IsFeatured}";
                    executionsByQuery[key] = executionsByQuery.GetValueOrDefault(key) + 1;
                    return Task.FromResult<object>(Result<PagedResult<ProductSummaryDto>>.Success(
                        new([CreateSummary(SampleProductId, $"Query:{key}")], browse.Search.Page, browse.Search.PageSize, 20)));
                }

                if (request is ListProductReviews reviews)
                {
                    var key = $"reviews|{reviews.Page}|{reviews.PageSize}";
                    executionsByQuery[key] = executionsByQuery.GetValueOrDefault(key) + 1;
                    var review = new ProductReviewDto(Guid.NewGuid(), 5, $"ReviewPage:{reviews.Page}", DateTime.UtcNow, null);
                    return Task.FromResult<object>(Result<ProductReviewsDto>.Success(
                        new(reviews.ProductId, RecordingSender.Version, new([review], reviews.Page, reviews.PageSize, 10))));
                }

                throw new InvalidOperationException($"Unexpected request: {request.GetType().Name}");
            }
        };

        await using var factory = new CatalogApiFactory(sender: sender);
        using var client = factory.CreateClient();

        var categoryId = Guid.Parse("55555555-5555-5555-5555-555555555555");
        var urls = new[]
        {
            "/api/catalog/products?page=1&pageSize=10",
            "/api/catalog/products?page=2&pageSize=10",
            "/api/catalog/products?sort=BasePrice",
            $"/api/catalog/products?categoryId={categoryId}",
            "/api/catalog/products?isFeatured=true"
        };

        var firstPassBodies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var url in urls)
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var payload = await response.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
            firstPassBodies[url] = Assert.Single(payload!.Items).Name;
        }

        // Every distinct query parameter combination must yield its own unique response
        Assert.Equal(urls.Length, firstPassBodies.Values.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(urls.Length, executionsByQuery.Count);
        Assert.All(executionsByQuery.Values, count => Assert.Equal(1, count));

        // Repeating each URL in reverse order must serve the exact matching cached response without re-executing
        foreach (var url in urls.Reverse())
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.NotNull(response.Headers.Age);
            var payload = await response.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
            Assert.Equal(firstPassBodies[url], Assert.Single(payload!.Items).Name);
        }

        Assert.All(executionsByQuery.Values, count => Assert.Equal(1, count));

        // Product reviews pagination also varies by query parameters
        var reviewsPage1 = await client.GetFromJsonAsync<ProductReviewsDto>($"/api/catalog/products/{SampleProductId}/reviews?page=1&pageSize=5");
        var reviewsPage2 = await client.GetFromJsonAsync<ProductReviewsDto>($"/api/catalog/products/{SampleProductId}/reviews?page=2&pageSize=5");
        Assert.Equal("ReviewPage:1", Assert.Single(reviewsPage1!.Reviews.Items).Comment);
        Assert.Equal("ReviewPage:2", Assert.Single(reviewsPage2!.Reviews.Items).Comment);

        var reviewsPage1Cached = await client.GetFromJsonAsync<ProductReviewsDto>($"/api/catalog/products/{SampleProductId}/reviews?page=1&pageSize=5");
        Assert.Equal("ReviewPage:1", Assert.Single(reviewsPage1Cached!.Reviews.Items).Comment);
        Assert.Equal(1, executionsByQuery["reviews|1|5"]);
        Assert.Equal(1, executionsByQuery["reviews|2|5"]);
    }

    // Test 4: Different Cache Durations
    [Theory]
    [InlineData("/api/catalog/products", 60)]
    [InlineData("/api/catalog/products/11111111-1111-1111-1111-111111111111", 60)]
    [InlineData("/api/catalog/products/11111111-1111-1111-1111-111111111111/reviews?page=1&pageSize=10", 60)]
    [InlineData("/api/catalog/brands", 300)]
    [InlineData("/api/catalog/categories", 300)]
    public async Task Public_catalog_endpoints_emit_intended_cache_control_durations(string path, int expectedSeconds)
    {
        shared.Sender.Reset();
        using var client = shared.Factory.CreateClient();

        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(response.Headers.CacheControl);
        Assert.True(response.Headers.CacheControl.Public);
        Assert.False(response.Headers.CacheControl.NoStore);
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), response.Headers.CacheControl.MaxAge);
    }

    // Test 5: Protected Endpoints & Authorization Header Semantics
    [Theory]
    [InlineData("/api/auth/me", false)]
    [InlineData("/api/cart", false)]
    [InlineData("/api/wishlist", false)]
    [InlineData("/api/orders", false)]
    [InlineData("/api/payments/orders/11111111-1111-1111-1111-111111111111", false)]
    [InlineData("/api/catalog/admin/products", true)]
    [InlineData("/api/catalog/admin/products/deleted", true)]
    public async Task Protected_endpoints_are_never_publicly_cached_and_enforce_authorization(string path, bool requireAdmin)
    {
        var executions = 0;
        shared.Sender.Reset((request, _) =>
        {
            Interlocked.Increment(ref executions);
            return Task.FromResult<object>(request switch
            {
                GetCurrentUserQuery q => Result<AuthUser>.Success(new(q.UserId, "user@example.test", [AuthRoles.Customer])),
                GetCart => Result<CartDto>.Success(new(Guid.NewGuid(), [], 0m)),
                GetWishlist => Result<WishlistDto>.Success(new(Guid.NewGuid(), [], 1, 20, 0)),
                GetCustomerOrdersQuery => Result<OrdersPagedResult<OrderSummaryDto>>.Success(new([], 1, 20, 0)),
                GetPaymentByOrderIdQuery q => Result<PaymentDto>.Success(new(
                    Guid.NewGuid(), q.OrderId, "ORD-0001", "cache-test-user", "Simulated", PaymentStatus.Pending,
                    100m, "USD", null, null, null, null, null, null, 0,
                    DateTime.UtcNow, null, null, null, null, null, null)),
                ListAdminProducts or ListDeletedProducts => Result<PagedResult<ProductSummaryDto>>.Success(new([], 1, 20, 0)),
                _ => throw new InvalidOperationException($"Unexpected request: {request.GetType().Name}")
            });
        });

        var factory = shared.Factory;
        using var authedClient = requireAdmin
            ? factory.CreateAdminClient()
            : CreateAuthenticatedClient(factory, AuthRoles.Customer);
        using var anonymousClient = factory.CreateClient();

        // First authenticated call
        using var first = await authedClient.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(1, executions);
        Assert.NotNull(first.Headers.CacheControl);
        Assert.False(first.Headers.CacheControl.Public);
        Assert.True(first.Headers.CacheControl.NoStore);
        Assert.Null(first.Headers.Age);

        // Second authenticated call must execute again (never served from cache)
        using var second = await authedClient.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(2, executions);
        Assert.Null(second.Headers.Age);

        // Anonymous request must still be rejected by authorization middleware (never served from cache)
        using var unauthenticated = await anonymousClient.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);
        Assert.Equal(2, executions);
    }

    [Fact]
    public async Task Real_time_inventory_availability_endpoint_remains_uncached()
    {
        var executions = 0;
        shared.Sender.Reset((request, _) =>
        {
            Interlocked.Increment(ref executions);
            return Task.FromResult<object>(request switch
            {
                GetAvailableStock q => Result<ProductAvailabilityDto>.Success(
                    new(q.ProductId, 10, true, [])),
                _ => throw new InvalidOperationException($"Unexpected request: {request.GetType().Name}")
            });
        });

        using var client = shared.Factory.CreateClient();

        using var first = await client.GetAsync($"/api/inventory/{SampleProductId}/availability");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.True(first.Headers.CacheControl?.NoStore);
        Assert.False(first.Headers.CacheControl?.Public);

        using var second = await client.GetAsync($"/api/inventory/{SampleProductId}/availability");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(2, executions);
        Assert.Null(second.Headers.Age);
    }

    [Fact]
    public async Task Public_catalog_request_with_authorization_header_bypasses_response_cache()
    {
        var executions = 0;
        var sender = new RecordingSender
        {
            Handler = (_, _) =>
            {
                var count = Interlocked.Increment(ref executions);
                return Task.FromResult<object>(Result<IReadOnlyList<BrandLookupDto>>.Success(
                    [new BrandLookupDto(Guid.NewGuid(), $"Brand {count}")]));
            }
        };

        await using var factory = new CatalogApiFactory(sender: sender);
        using var anonymousClient = factory.CreateClient();
        using var authedClient = CreateAuthenticatedClient(factory, AuthRoles.Customer);

        // Populate server response cache anonymously
        using var anon1 = await anonymousClient.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, anon1.StatusCode);
        Assert.Equal(1, executions);

        // Request with Authorization header must NOT be served from cache per RFC 7234 / ResponseCachingMiddleware rules
        using var authed1 = await authedClient.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, authed1.StatusCode);
        Assert.Equal(2, executions);
        Assert.Null(authed1.Headers.Age);

        using var authed2 = await authedClient.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, authed2.StatusCode);
        Assert.Equal(3, executions);
        Assert.Null(authed2.Headers.Age);

        // Subsequent anonymous request still hits the cached anonymous entry
        using var anon2 = await anonymousClient.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, anon2.StatusCode);
        Assert.Equal(3, executions);
        Assert.NotNull(anon2.Headers.Age);
    }

    // Test 6: Cache Expiration
    [Fact]
    public async Task Expired_cached_response_is_not_reused_and_regenerates_fresh_response()
    {
        var executions = 0;
        var sender = new RecordingSender
        {
            Handler = (_, _) =>
            {
                var count = Interlocked.Increment(ref executions);
                return Task.FromResult<object>(Result<IReadOnlyList<BrandLookupDto>>.Success(
                    [new BrandLookupDto(Guid.NewGuid(), $"Brand v{count}")]));
            }
        };

        await using var baseFactory = new CatalogApiFactory(sender: sender);
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
                services.Configure<MvcOptions>(options =>
                    options.Conventions.Add(new ShortResponseCacheDurationConvention(durationSeconds: 1)))));

        using var client = factory.CreateClient();

        // 1. Cache Miss -> stores response with max-age=1
        using var first = await client.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(1), first.Headers.CacheControl?.MaxAge);
        Assert.Equal(1, executions);
        var firstBrands = await first.Content.ReadFromJsonAsync<BrandLookupDto[]>();
        Assert.Equal("Brand v1", Assert.Single(firstBrands!).Name);

        // 2. Immediate repeat -> Cache Hit before expiration
        using var cached = await client.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, cached.StatusCode);
        Assert.Equal(1, executions);
        var cachedBrands = await cached.Content.ReadFromJsonAsync<BrandLookupDto[]>();
        Assert.Equal("Brand v1", Assert.Single(cachedBrands!).Name);

        // 3. Wait past the 1-second TTL (accounting for HTTP Date 1-second resolution)
        await Task.Delay(TimeSpan.FromMilliseconds(2100));

        // 4. After expiration -> Cache Miss, underlying handler executes and returns fresh data
        using var refreshed = await client.GetAsync("/api/catalog/brands");
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.Equal(2, executions);
        var refreshedBrands = await refreshed.Content.ReadFromJsonAsync<BrandLookupDto[]>();
        Assert.Equal("Brand v2", Assert.Single(refreshedBrands!).Name);
    }

    // Test 7: Client Cache Directives (Cache-Control: no-cache and Cache-Control: max-age=0)
    [Fact]
    public async Task Client_no_cache_and_max_age_zero_directives_bypass_cached_response()
    {
        var executions = 0;
        var sender = new RecordingSender
        {
            Handler = (_, _) =>
            {
                var count = Interlocked.Increment(ref executions);
                return Task.FromResult<object>(Result<PagedResult<ProductSummaryDto>>.Success(
                    new([CreateSummary(SampleProductId, $"Product v{count}")], 1, 20, 1)));
            }
        };

        await using var factory = new CatalogApiFactory(sender: sender);
        using var client = factory.CreateClient();

        // Populate cache (miss -> execution #1)
        using var initial = await client.GetAsync("/api/catalog/products");
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        Assert.Equal(1, executions);

        // Normal repeat is a cache hit (still execution #1)
        using var hit = await client.GetAsync("/api/catalog/products");
        Assert.Equal(HttpStatusCode.OK, hit.StatusCode);
        Assert.Equal(1, executions);
        Assert.Equal("Product v1", Assert.Single((await hit.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>())!.Items).Name);

        // Client sends Cache-Control: no-cache -> middleware must NOT serve cached entry; re-executes handler (#2)
        using var noCacheRequest = new HttpRequestMessage(HttpMethod.Get, "/api/catalog/products");
        noCacheRequest.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        using var noCacheResponse = await client.SendAsync(noCacheRequest);
        Assert.Equal(HttpStatusCode.OK, noCacheResponse.StatusCode);
        Assert.Equal(2, executions);
        Assert.Null(noCacheResponse.Headers.Age);
        Assert.Equal("Product v2", Assert.Single((await noCacheResponse.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>())!.Items).Name);

        // Client sends Cache-Control: max-age=0 -> middleware must NOT serve aged cached entry; re-executes handler (#3)
        await Task.Delay(TimeSpan.FromMilliseconds(50));
        using var maxAgeZeroRequest = new HttpRequestMessage(HttpMethod.Get, "/api/catalog/products");
        maxAgeZeroRequest.Headers.CacheControl = new CacheControlHeaderValue { MaxAge = TimeSpan.Zero };
        using var maxAgeZeroResponse = await client.SendAsync(maxAgeZeroRequest);
        Assert.Equal(HttpStatusCode.OK, maxAgeZeroResponse.StatusCode);
        Assert.Equal(3, executions);
        Assert.Null(maxAgeZeroResponse.Headers.Age);
        Assert.Equal("Product v3", Assert.Single((await maxAgeZeroResponse.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>())!.Items).Name);
    }

    // End-to-End SQL Server integration test reusing existing LocalDB fixture
    [SqlServerFact]
    public async Task Sql_server_catalog_responses_cache_per_query_and_preserve_etag_until_expiry()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var brand = Brand.Create(BrandId.New(), BrandName.From("North Star"));
        var category = Category.Create(CategoryId.New(), CategoryName.From("Outerwear"));
        var product1 = Product.Create(ProductId.New(), ProductName.From("Alpha Coat"), ProductDescription.From("Warm"),
            ProductPrice.From(120), ProductSku.From("CACHE-ALPHA"));
        product1.AssignBrand(brand);
        product1.AssignCategory(category);
        var product2 = Product.Create(ProductId.New(), ProductName.From("Beta Parka"), ProductDescription.From("Waterproof"),
            ProductPrice.From(180), ProductSku.From("CACHE-BETA"));
        product2.AssignBrand(brand);
        product2.AssignCategory(category);

        await using (var context = database.CreateContext())
        {
            context.Products.AddRange(product1, product2);
            await context.SaveChangesAsync();
        }

        await using var factory = new CatalogApiFactory(database.ConnectionString);
        using var publicClient = factory.CreateClient();
        using var adminClient = factory.CreateAdminClient();

        // Cache page 1 and page 2 separately against SQL Server
        using var page1Miss = await publicClient.GetAsync("/api/catalog/products?page=1&pageSize=1&sort=name&descending=false");
        Assert.Equal(HttpStatusCode.OK, page1Miss.StatusCode);
        Assert.True(page1Miss.Headers.CacheControl?.Public);
        Assert.Equal(TimeSpan.FromSeconds(60), page1Miss.Headers.CacheControl?.MaxAge);
        var page1First = await page1Miss.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
        Assert.Equal("Alpha Coat", Assert.Single(page1First!.Items).Name);

        using var page2Miss = await publicClient.GetAsync("/api/catalog/products?page=2&pageSize=1&sort=name&descending=false");
        Assert.Equal(HttpStatusCode.OK, page2Miss.StatusCode);
        var page2First = await page2Miss.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>();
        Assert.Equal("Beta Parka", Assert.Single(page2First!.Items).Name);

        // Cache product details and verify ETag header is preserved on cache hit
        using var detailsMiss = await publicClient.GetAsync($"/api/catalog/products/{product1.Id.Value}");
        Assert.Equal(HttpStatusCode.OK, detailsMiss.StatusCode);
        var originalEtag = detailsMiss.Headers.ETag?.ToString();
        Assert.False(string.IsNullOrWhiteSpace(originalEtag));

        // Mutate product1 via Admin endpoint (authenticated -> bypasses cache)
        using var updateRequest = new HttpRequestMessage(HttpMethod.Put, $"/api/catalog/admin/products/{product1.Id.Value}")
        {
            Content = JsonContent.Create(new
            {
                name = "Alpha Coat Updated",
                description = "Updated description",
                sku = "CACHE-ALPHA",
                basePrice = 150m,
                isFeatured = true,
                brandId = brand.Id.Value,
                categoryId = category.Id.Value
            })
        };
        updateRequest.Headers.TryAddWithoutValidation("If-Match", originalEtag!);
        using var updated = await adminClient.SendAsync(updateRequest);
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        // Public anonymous GET still serves cached pre-mutation representation (proves server cache hit without DB query)
        using var detailsHit = await publicClient.GetAsync($"/api/catalog/products/{product1.Id.Value}");
        Assert.Equal(HttpStatusCode.OK, detailsHit.StatusCode);
        Assert.NotNull(detailsHit.Headers.Age);
        Assert.Equal(originalEtag, detailsHit.Headers.ETag?.ToString());
        var cachedDetails = await detailsHit.Content.ReadFromJsonAsync<ProductDetailsDto>();
        Assert.Equal("Alpha Coat", cachedDetails!.Name);

        // Page 1 and page 2 cached entries remain distinct and intact
        using var page1Hit = await publicClient.GetAsync("/api/catalog/products?page=1&pageSize=1&sort=name&descending=false");
        Assert.NotNull(page1Hit.Headers.Age);
        Assert.Equal("Alpha Coat", Assert.Single((await page1Hit.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>())!.Items).Name);

        using var page2Hit = await publicClient.GetAsync("/api/catalog/products?page=2&pageSize=1&sort=name&descending=false");
        Assert.NotNull(page2Hit.Headers.Age);
        Assert.Equal("Beta Parka", Assert.Single((await page2Hit.Content.ReadFromJsonAsync<PagedResult<ProductSummaryDto>>())!.Items).Name);

        // Admin endpoint sees the updated value immediately (never served from cache)
        using var adminDetails = await adminClient.GetAsync($"/api/catalog/admin/products/{product1.Id.Value}");
        Assert.Equal(HttpStatusCode.OK, adminDetails.StatusCode);
        Assert.True(adminDetails.Headers.CacheControl?.NoStore);
        var freshAdminDetails = await adminDetails.Content.ReadFromJsonAsync<ProductDetailsDto>();
        Assert.Equal("Alpha Coat Updated", freshAdminDetails!.Name);
    }

    private static HttpClient CreateAuthenticatedClient(CatalogApiFactory factory, string role)
    {
        var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue("cache-test-user", "cache-test@example.test", [role]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    private static ProductSummaryDto CreateSummary(Guid id, string name) =>
        new(id, name, "SKU-1", 100m, null, true, false, 4.5m, RecordingSender.Version,
            null, null, null, null, DateTime.UtcNow, null, null, true);

    private sealed class ShortResponseCacheDurationConvention(int durationSeconds) : IActionModelConvention
    {
        public void Apply(ActionModel action)
        {
            for (var i = 0; i < action.Filters.Count; i++)
            {
                if (action.Filters[i] is ResponseCacheAttribute { NoStore: false } existing)
                {
                    action.Filters[i] = new ResponseCacheAttribute
                    {
                        Duration = durationSeconds,
                        Location = existing.Location,
                        NoStore = existing.NoStore,
                        VaryByHeader = existing.VaryByHeader,
                        VaryByQueryKeys = existing.VaryByQueryKeys
                    };
                }
            }
        }
    }
}
