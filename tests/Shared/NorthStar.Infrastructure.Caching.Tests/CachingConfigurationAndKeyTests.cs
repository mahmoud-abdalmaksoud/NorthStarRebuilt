using System.Buffers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Common.Caching;
using NorthStar.Infrastructure.Caching.Configuration;
using NorthStar.Infrastructure.Caching.Diagnostics;
using StackExchange.Redis;
using Xunit;

namespace NorthStar.Infrastructure.Caching.Tests;

public sealed class CachingConfigurationAndKeyTests
{
    [Fact]
    public void Options_validation_rejects_local_expiration_greater_or_equal_to_distributed_expiration()
    {
        var validator = new CachingOptionsValidator();

        var invalidDefault = new CachingOptions
        {
            DefaultDistributedExpiration = TimeSpan.FromSeconds(30),
            DefaultLocalExpiration = TimeSpan.FromSeconds(30)
        };
        var resultDefault = validator.Validate(null, invalidDefault);
        Assert.True(resultDefault.Failed);

        var invalidPolicy = new CachingOptions
        {
            DefaultDistributedExpiration = TimeSpan.FromMinutes(10),
            DefaultLocalExpiration = TimeSpan.FromSeconds(30),
            Policies = new Dictionary<string, CachePolicySettings>(StringComparer.OrdinalIgnoreCase)
            {
                ["Catalog.ProductListing"] = new()
                {
                    DistributedExpiration = TimeSpan.FromSeconds(20),
                    LocalExpiration = TimeSpan.FromSeconds(25)
                }
            }
        };
        var resultPolicy = validator.Validate(null, invalidPolicy);
        Assert.True(resultPolicy.Failed);
    }

    [Fact]
    public void Options_validation_accepts_default_production_settings()
    {
        var validator = new CachingOptionsValidator();
        var options = new CachingOptions
        {
            DefaultDistributedExpiration = TimeSpan.FromMinutes(10),
            DefaultLocalExpiration = TimeSpan.FromSeconds(30),
            Policies = new Dictionary<string, CachePolicySettings>(StringComparer.OrdinalIgnoreCase)
            {
                ["Catalog.ProductListing"] = new() { DistributedExpiration = TimeSpan.FromMinutes(2), LocalExpiration = TimeSpan.FromSeconds(30) },
                ["Catalog.Categories"] = new() { DistributedExpiration = TimeSpan.FromMinutes(30), LocalExpiration = TimeSpan.FromSeconds(30) },
                ["Catalog.Brands"] = new() { DistributedExpiration = TimeSpan.FromMinutes(30), LocalExpiration = TimeSpan.FromSeconds(30) }
            }
        };

        var result = validator.Validate(null, options);
        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Listing_cache_key_normalizes_equivalent_search_terms_and_varies_by_all_filter_parameters()
    {
        var brandA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var categoryA = Guid.Parse("22222222-2222-2222-2222-222222222222");

        var search1 = new ProductSearch(1, 20, "  Winter   Jacket ", brandA, categoryA, true, ProductSort.BasePrice, false);
        var search2 = new ProductSearch(1, 20, "winter jacket", brandA, categoryA, true, ProductSort.BasePrice, false);

        // Equivalent search text normalizes to the exact same key (no duplicate entries).
        Assert.Equal(
            CatalogCacheConventions.Keys.ProductListing(search1),
            CatalogCacheConventions.Keys.ProductListing(search2));

        // Every parameter that affects results produces a distinct key.
        var variants = new[]
        {
            CatalogCacheConventions.Keys.ProductListing(search1),
            CatalogCacheConventions.Keys.ProductListing(search1 with { Page = 2 }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { PageSize = 10 }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { Sort = ProductSort.Name }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { Descending = true }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { BrandId = null }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { CategoryId = null }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { IsFeatured = false }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { IsFeatured = null }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { Search = "summer coat" }),
            CatalogCacheConventions.Keys.ProductListing(search1 with { Search = null })
        };

        Assert.Equal(variants.Length, variants.Distinct(StringComparer.Ordinal).Count());

        // Raw user search string is hashed rather than embedded verbatim in cache keys.
        Assert.DoesNotContain("winter", CatalogCacheConventions.Keys.ProductListing(search1), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Deep_pagination_bypasses_cache_to_prevent_unbounded_key_cardinality()
    {
        var cachedQuery = new BrowseProducts(new ProductSearch(Page: CatalogCacheConventions.MaxCachedListingPage));
        var bypassedQuery = new BrowseProducts(new ProductSearch(Page: CatalogCacheConventions.MaxCachedListingPage + 1));

        Assert.False(cachedQuery.BypassCache);
        Assert.True(bypassedQuery.BypassCache);
    }

    [Fact]
    public void Scoped_cache_keys_never_leak_or_collide_between_users_tenants_or_public_keys()
    {
        var productId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
        var publicKey = CatalogCacheConventions.Keys.ProductDetails(productId);
        var userAKey = CatalogCacheConventions.Keys.Scoped("user", "user-alpha", publicKey);
        var userBKey = CatalogCacheConventions.Keys.Scoped("user", "user-beta", publicKey);
        var tenantAKey = CatalogCacheConventions.Keys.Scoped("tenant", "tenant-1", publicKey);
        var tenantBKey = CatalogCacheConventions.Keys.Scoped("tenant", "tenant-2", publicKey);

        var allKeys = new[] { publicKey, userAKey, userBKey, tenantAKey, tenantBKey };
        Assert.Equal(allKeys.Length, allKeys.Distinct(StringComparer.Ordinal).Count());
        // Raw user/tenant identifiers are hashed so sensitive IDs are not exposed in key names.
        Assert.DoesNotContain("user-alpha", userAKey, StringComparison.Ordinal);
        Assert.DoesNotContain("tenant-1", tenantAKey, StringComparison.Ordinal);
    }

    [Fact]
    public void Admin_and_deleted_catalog_queries_are_explicitly_not_cacheable()
    {
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(GetAdminProduct)));
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListAdminProducts)));
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(GetDeletedProduct)));
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListDeletedProducts)));
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListAdminProductReviews)));
        Assert.False(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListDeletedProductReviews)));

        // Public queries explicitly opt in.
        Assert.True(typeof(ICacheableQuery).IsAssignableFrom(typeof(GetProduct)));
        Assert.True(typeof(ICacheableQuery).IsAssignableFrom(typeof(BrowseProducts)));
        Assert.True(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListCategories)));
        Assert.True(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListBrands)));
        Assert.True(typeof(ICacheableQuery).IsAssignableFrom(typeof(ListProductReviews)));
    }

    [Fact]
    public void Distributed_cache_decorator_preserves_IBufferDistributedCache_contract()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Redis"] = "127.0.0.1:6379",
            ["Caching:Enabled"] = "true",
            ["Caching:Redis:Enabled"] = "true",
            ["Caching:Redis:AbortOnConnectFail"] = "false"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNorthStarCaching(config);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var distributedCache = provider.GetRequiredService<IDistributedCache>();
        Assert.IsAssignableFrom<IBufferDistributedCache>(distributedCache);
    }

    [Fact]
    public async Task Observing_distributed_cache_suppresses_tag_probe_failures_and_rethrows_data_key_failures()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Redis"] = "127.0.0.1:1",
            ["Caching:Enabled"] = "true",
            ["Caching:Redis:Enabled"] = "true",
            ["Caching:Redis:ConnectTimeoutMilliseconds"] = "200",
            ["Caching:Redis:SyncTimeoutMilliseconds"] = "200",
            ["Caching:Redis:AsyncTimeoutMilliseconds"] = "200",
            ["Caching:Redis:ConnectRetry"] = "0",
            ["Caching:Redis:AbortOnConnectFail"] = "false"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNorthStarCaching(config);

        await using var provider = services.BuildServiceProvider();
        var cache = (IBufferDistributedCache)provider.GetRequiredService<IDistributedCache>();
        var availability = provider.GetRequiredService<IRedisAvailabilityTracker>();
        var writer = new ArrayBufferWriter<byte>();

        // Internal HybridCache tag probes return null/false during Redis outage so L1 is not poisoned
        Assert.Null(cache.Get("__MSFT_HCT__*"));
        Assert.Null(await cache.GetAsync("__MSFT_HCT__*"));
        Assert.False(cache.TryGet("__MSFT_HCT__*", writer));
        Assert.False(await cache.TryGetAsync("__MSFT_HCT__*", writer));
        Assert.False(availability.IsAvailable);

        // Regular data keys still propagate RedisConnectionException to HybridCache
        Assert.Throws<RedisConnectionException>(() => cache.Get("catalog:product:v1:test"));
        await Assert.ThrowsAsync<RedisConnectionException>(() => cache.GetAsync("catalog:product:v1:test"));
        Assert.Throws<RedisConnectionException>(() => cache.TryGet("catalog:product:v1:test", writer));
        await Assert.ThrowsAsync<RedisConnectionException>(async () => await cache.TryGetAsync("catalog:product:v1:test", writer));
    }
}
