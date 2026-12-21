using System.Net;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Application.Catalog;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Categories;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Domain.Products;
using NorthStar.Domain.Products.ValueObjects;
using NorthStar.Infrastructure.Caching.Diagnostics;
using NorthStar.Infrastructure.Caching.HealthChecks;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Infrastructure.Caching.Tests;

[Collection(RedisContainerCollection.Name)]
public sealed class CatalogHybridCachingSqlServerIntegrationTests(RedisTestContainerFixture redis)
{
    [SqlServerFact]
    public async Task Product_update_invalidates_details_and_listings_while_failed_transactions_preserve_cache()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var brand = Brand.Create(BrandId.New(), BrandName.From("North Star"));
        var category = Category.Create(CategoryId.New(), CategoryName.From("Outerwear"));
        var product = Product.Create(
            ProductId.New(),
            ProductName.From("Glacier Shell"),
            ProductDescription.From("Waterproof alpine shell"),
            ProductPrice.From(210m),
            ProductSku.From("GLACIER-01"));
        product.AssignBrand(brand);
        product.AssignCategory(category);

        await using (var seedContext = database.CreateContext())
        {
            seedContext.Products.Add(product);
            await seedContext.SaveChangesAsync();
        }

        var ns = $"catalog-sql:{Guid.NewGuid():N}:";
        var logs1 = new CapturingLoggerProvider();
        var logs2 = new CapturingLoggerProvider();

        var readCounter1 = new CountingProductReadRepositoryFactory();
        var readCounter2 = new CountingProductReadRepositoryFactory();

        await using var instance1 = BuildCatalogProvider(database.ConnectionString, ns, logs1, readCounter1);
        await using var instance2 = BuildCatalogProvider(database.ConnectionString, ns, logs2, readCounter2);

        // 1. Cold read on Instance 1 -> queries SQL Server once.
        ProductDetailsDto initialDetails;
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var detailsResult = await sender.Send(new GetProduct(product.Id.Value));
            Assert.True(detailsResult.IsSuccess);
            initialDetails = detailsResult.Value;
            Assert.Equal("Glacier Shell", initialDetails.Name);
            Assert.Equal(210m, initialDetails.BasePrice);
            Assert.Equal(1, readCounter1.GetCalls);

            // Also warm listing cache.
            var listResult = await sender.Send(new BrowseProducts(new ProductSearch(1, 20, "glacier")));
            Assert.True(listResult.IsSuccess);
            Assert.Equal("Glacier Shell", Assert.Single(listResult.Value.Items).Name);
            Assert.Equal(1, readCounter1.ListCalls);
        }

        // 2. Repeated read on Instance 1 -> L1 hit (no SQL Server query).
        logs1.Clear();
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var cached = await sender.Send(new GetProduct(product.Id.Value));
            Assert.True(cached.IsSuccess);
            Assert.Equal("Glacier Shell", cached.Value.Name);
            Assert.Equal(1, readCounter1.GetCalls);
            Assert.Contains(logs1.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.L1Hit);
        }

        // 3. Read on Instance 2 (cold L1, shared Redis L2) -> L2_HIT (0 SQL Server queries on Instance 2).
        await using (var scope = instance2.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var fromRedis = await sender.Send(new GetProduct(product.Id.Value));
            Assert.True(fromRedis.IsSuccess);
            Assert.Equal("Glacier Shell", fromRedis.Value.Name);
            Assert.Equal(0, readCounter2.GetCalls);
            Assert.Contains(logs2.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.L2Hit);
        }

        // 4. Failed update (stale/invalid optimistic concurrency version -> transaction rolled back)
        // MUST NOT invalidate the cache!
        logs1.Clear();
        var bogusVersion = Convert.ToBase64String(new byte[] { 0, 0, 0, 0, 0, 0, 0, 1 });
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var failedUpdate = await sender.Send(new UpdateProduct(
                product.Id.Value,
                bogusVersion,
                "Should Not Persist",
                "Desc",
                "GLACIER-01",
                250m,
                null,
                false,
                brand.Id.Value,
                category.Id.Value));
            Assert.False(failedUpdate.IsSuccess);
        }

        Assert.DoesNotContain(logs1.Entries, e => e.GetString("CacheOutcome") == CacheOutcomes.CacheInvalidated);

        // Cache entry is still intact on L1 (0 additional DB calls).
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var stillCached = await sender.Send(new GetProduct(product.Id.Value));
            Assert.Equal("Glacier Shell", stillCached.Value.Name);
            Assert.Equal(1, readCounter1.GetCalls);
        }

        // 5. Valid product update -> commits to SQL Server and invalidates both details AND listing caches!
        logs1.Clear();
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var updateResult = await sender.Send(new UpdateProduct(
                product.Id.Value,
                initialDetails.Version,
                "Glacier Shell Pro",
                "Upgraded waterproof alpine shell",
                "GLACIER-01",
                245m,
                220m,
                true,
                brand.Id.Value,
                category.Id.Value));
            Assert.True(updateResult.IsSuccess);
        }

        Assert.Contains(logs1.Entries, e =>
            e.Level == LogLevel.Information &&
            e.GetString("CacheOutcome") == CacheOutcomes.CacheInvalidated &&
            e.GetString("Module") == "Catalog");

        // 6. Next GetProduct AND BrowseProducts on Instance 1 query SQL Server and return the updated values!
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var refreshedDetails = await sender.Send(new GetProduct(product.Id.Value));
            Assert.True(refreshedDetails.IsSuccess);
            Assert.Equal("Glacier Shell Pro", refreshedDetails.Value.Name);
            Assert.Equal(245m, refreshedDetails.Value.BasePrice);
            Assert.Equal(220m, refreshedDetails.Value.DiscountPrice);
            Assert.Equal(2, readCounter1.GetCalls);

            var refreshedList = await sender.Send(new BrowseProducts(new ProductSearch(1, 20, "glacier")));
            Assert.True(refreshedList.IsSuccess);
            var item = Assert.Single(refreshedList.Value.Items);
            Assert.Equal("Glacier Shell Pro", item.Name);
            Assert.Equal(245m, item.BasePrice);
            Assert.Equal(2, readCounter1.ListCalls);
        }

        // 7. Admin query is NEVER cached and always queries SQL Server directly.
        await using (var scope = instance1.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var adminFirst = await sender.Send(new GetAdminProduct(product.Id.Value));
            var adminSecond = await sender.Send(new GetAdminProduct(product.Id.Value));
            Assert.True(adminFirst.IsSuccess);
            Assert.True(adminSecond.IsSuccess);
            Assert.Equal(4, readCounter1.GetCalls); // +2 direct DB reads, never cached
        }
    }

    [SqlServerFact]
    public async Task Category_and_brand_mutations_invalidate_cached_lookups_after_commit()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        var ns = $"catalog-lookups:{Guid.NewGuid():N}:";
        var logs = new CapturingLoggerProvider();
        var readCounter = new CountingProductReadRepositoryFactory();

        await using var provider = BuildCatalogProvider(database.ConnectionString, ns, logs, readCounter);

        // Warm empty brands & categories caches.
        await using (var scope = provider.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var brands1 = await sender.Send(new ListBrands());
            var brands2 = await sender.Send(new ListBrands());
            Assert.Empty(brands1.Value);
            Assert.Empty(brands2.Value);
            Assert.Equal(1, readCounter.ListBrandsCalls);

            var cats1 = await sender.Send(new ListCategories());
            var cats2 = await sender.Send(new ListCategories());
            Assert.Empty(cats1.Value);
            Assert.Empty(cats2.Value);
            Assert.Equal(1, readCounter.ListCategoriesCalls);
        }

        // Create a brand via MediatR command -> invalidates ListBrands cache.
        await using (var scope = provider.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var createdBrand = await sender.Send(new CreateBrand("Aurora"));
            Assert.True(createdBrand.IsSuccess);

            var brandsAfter = await sender.Send(new ListBrands());
            Assert.Equal("Aurora", Assert.Single(brandsAfter.Value).Name);
            Assert.Equal(2, readCounter.ListBrandsCalls);
        }

        // Create and update a category via CategoryAdminService -> invalidates ListCategories cache.
        Guid categoryId;
        string categoryVersion;
        await using (var scope = provider.CreateAsyncScope())
        {
            var categoryAdmin = scope.ServiceProvider.GetRequiredService<ICategoryAdminService>();
            var actor = new CategoryActorContext("admin-1", "Admin", null);
            var created = await categoryAdmin.CreateAsync(new CreateAdminCategoryCommand("Footwear", null, null, true, actor));
            Assert.True(created.IsSuccess);
            categoryId = created.Value.Id;
            categoryVersion = created.Value.Version;

            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            var catsAfterCreate = await sender.Send(new ListCategories());
            Assert.Equal("Footwear", Assert.Single(catsAfterCreate.Value).Name);
            Assert.Equal(2, readCounter.ListCategoriesCalls);

            var updated = await categoryAdmin.UpdateAsync(new UpdateAdminCategoryCommand(
                categoryId, categoryVersion, "Alpine Footwear", null, null, true, actor));
            Assert.True(updated.IsSuccess);

            var catsAfterUpdate = await sender.Send(new ListCategories());
            Assert.Equal("Alpine Footwear", Assert.Single(catsAfterUpdate.Value).Name);
            Assert.Equal(3, readCounter.ListCategoriesCalls);
        }
    }

    [SqlServerFact]
    public async Task Api_health_endpoint_reports_degraded_200_when_redis_is_unavailable_and_healthy_when_reachable()
    {
        await using var fixture = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);

        await using var baseFactory = new CatalogApiFactory(fixture.ConnectionString);
        await using (var scope = baseFactory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            await db.Database.MigrateAsync();
        }

        // 1. Healthy Redis + Healthy SQL Server -> 200 Healthy with both checks listed.
        // Pass Redis settings directly to CatalogApiFactory so they are forwarded into Host Configuration
        // before WebApplication.CreateBuilder invokes AddNorthStarCaching.
        await using var healthyFactory = new CatalogApiFactory(
            fixture.ConnectionString,
            redisConnectionString: redis.ConnectionString,
            extraSettings: new Dictionary<string, string?>
            {
                ["Caching:Enabled"] = "true"
            });

        using var healthyClient = healthyFactory.CreateClient();
        using var healthyResponse = await healthyClient.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, healthyResponse.StatusCode);

        using (var doc = JsonDocument.Parse(await healthyResponse.Content.ReadAsStringAsync()))
        {
            Assert.Equal("Healthy", doc.RootElement.GetProperty("status").GetString());
            var redisCheck = Assert.Single(
                doc.RootElement.GetProperty("checks").EnumerateArray(),
                c => c.GetProperty("name").GetString() == DependencyInjection.RedisHealthCheckName);
            Assert.Equal("Healthy", redisCheck.GetProperty("status").GetString());
            Assert.Equal(RedisHealthCheck.HealthyDescription, redisCheck.GetProperty("description").GetString());
        }

        // 2. Unreachable Redis + Healthy SQL Server -> 200 Degraded (API remains available!).
        await using var degradedFactory = new CatalogApiFactory(
            fixture.ConnectionString,
            redisConnectionString: "127.0.0.1:1,password=secret-must-not-leak",
            extraSettings: new Dictionary<string, string?>
            {
                ["Caching:Enabled"] = "true",
                ["Caching:Redis:ConnectTimeoutMilliseconds"] = "300",
                ["Caching:Redis:HealthCheckTimeoutMilliseconds"] = "400",
                ["Caching:Redis:AbortOnConnectFail"] = "false"
            });

        using var degradedClient = degradedFactory.CreateClient();
        using var degradedResponse = await degradedClient.GetAsync("/api/health");
        var degradedBody = await degradedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, degradedResponse.StatusCode);
        Assert.DoesNotContain("secret-must-not-leak", degradedBody, StringComparison.OrdinalIgnoreCase);

        using (var doc = JsonDocument.Parse(degradedBody))
        {
            Assert.Equal("Degraded", doc.RootElement.GetProperty("status").GetString());
            var redisCheck = Assert.Single(
                doc.RootElement.GetProperty("checks").EnumerateArray(),
                c => c.GetProperty("name").GetString() == DependencyInjection.RedisHealthCheckName);
            Assert.Equal("Degraded", redisCheck.GetProperty("status").GetString());
            Assert.Equal(RedisHealthCheck.DegradedDescription, redisCheck.GetProperty("description").GetString());
        }
    }

    private ServiceProvider BuildCatalogProvider(
        string sqlConnectionString,
        string redisNamespace,
        CapturingLoggerProvider loggerProvider,
        CountingProductReadRepositoryFactory readCounter) =>
        redis.BuildCacheServiceProvider(redisNamespace, loggerProvider, configureServices: services =>
        {
            services.AddCatalogApplication();
            services.AddCatalogPersistence(sqlConnectionString);

            // Decorate IProductReadRepository cleanly to count real SQL Server read executions.
            var existingDescriptor = services.Single(d => d.ServiceType == typeof(IProductReadRepository));
            services.Remove(existingDescriptor);
            services.AddScoped(existingDescriptor.ImplementationType!);
            services.AddScoped<IProductReadRepository>(sp =>
                readCounter.Wrap((IProductReadRepository)sp.GetRequiredService(existingDescriptor.ImplementationType!)));
        });

    private sealed class CountingProductReadRepositoryFactory
    {
        private int _getCalls;
        private int _listCalls;
        private int _listBrandsCalls;
        private int _listCategoriesCalls;

        public int GetCalls => Volatile.Read(ref _getCalls);
        public int ListCalls => Volatile.Read(ref _listCalls);
        public int ListBrandsCalls => Volatile.Read(ref _listBrandsCalls);
        public int ListCategoriesCalls => Volatile.Read(ref _listCategoriesCalls);

        public IProductReadRepository Wrap(IProductReadRepository inner) =>
            new CountingProductReadRepository(inner, this);

        private sealed class CountingProductReadRepository(
            IProductReadRepository inner,
            CountingProductReadRepositoryFactory counter) : IProductReadRepository
        {
            public Task<PagedResult<ProductSummaryDto>> ListAsync(ProductSearch search, ProductReadScope scope, bool? isActive, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._listCalls);
                return inner.ListAsync(search, scope, isActive, cancellationToken);
            }

            public Task<ProductDetailsDto?> GetAsync(Guid id, ProductReadScope scope, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._getCalls);
                return inner.GetAsync(id, scope, cancellationToken);
            }

            public Task<ProductReviewsDto?> GetReviewsAsync(Guid productId, int page, int pageSize, ProductReadScope scope, CancellationToken cancellationToken) =>
                inner.GetReviewsAsync(productId, page, pageSize, scope, cancellationToken);

            public Task<IReadOnlyList<BrandLookupDto>> ListBrandsAsync(CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._listBrandsCalls);
                return inner.ListBrandsAsync(cancellationToken);
            }

            public Task<IReadOnlyList<CategoryLookupDto>> ListCategoriesAsync(CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref counter._listCategoriesCalls);
                return inner.ListCategoriesAsync(cancellationToken);
            }
        }
    }
}
