using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Infrastructure.Catalog.Search;
using Xunit;
using Xunit.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Tests;

/// <summary>
/// Live integration tests against the real Google Gemini API (using local .NET User Secrets)
/// and live local Elasticsearch 8.17.4 index. Strictly separated from mocked unit tests and
/// skipped unless NORTHSTAR_RUN_LIVE_GEMINI_TESTS=true is set in the environment.
/// Never logs or exposes API credentials.
/// </summary>
[Trait("Category", "LiveIntegration")]
public sealed class GoogleGeminiLiveIntegrationTests(ITestOutputHelper output)
{
    public sealed class LiveGeminiFactAttribute : FactAttribute
    {
        public LiveGeminiFactAttribute()
        {
            if (!string.Equals(
                Environment.GetEnvironmentVariable("NORTHSTAR_RUN_LIVE_GEMINI_TESTS"),
                "true",
                StringComparison.OrdinalIgnoreCase))
            {
                Skip = "Live Google Gemini integration test skipped: set NORTHSTAR_RUN_LIVE_GEMINI_TESTS=true to run against real Gemini API and Elasticsearch.";
            }
        }
    }

    private static IConfiguration BuildDevelopmentConfiguration()
    {
        var apiDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "src", "Host", "NorthStarRebuilt"));
        return new ConfigurationBuilder()
            .SetBasePath(apiDir)
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile("appsettings.Development.json", optional: false)
            .AddUserSecrets("NorthStarRebuilt-Catalog-Development")
            .AddEnvironmentVariables()
            .Build();
    }

    [LiveGeminiFact]
    public async Task Real_Google_Gemini_connectivity_and_embedding_generation_succeeds()
    {
        var config = BuildDevelopmentConfiguration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(config);

        await using var provider = services.BuildServiceProvider();
        var embeddingProvider = provider.GetRequiredService<IEmbeddingProvider>();
        var opts = provider.GetRequiredService<IOptions<SemanticSearchOptions>>().Value;

        Assert.True(embeddingProvider.IsEnabled);
        Assert.Equal(SemanticEmbeddingProviders.Google, embeddingProvider.ProviderName);
        Assert.False(string.IsNullOrWhiteSpace(opts.ApiKey));

        var gemini = Assert.IsType<GoogleGeminiEmbeddingProvider>(embeddingProvider);
        Assert.True(await gemini.CheckConnectivityAsync());

        var queryVec = await embeddingProvider.GenerateEmbeddingAsync("فستان أسود للسهرات", EmbeddingInputKind.Query);
        Assert.NotNull(queryVec);
        Assert.Equal(opts.Dimensions, queryVec!.Length);
        Assert.All(queryVec, v => Assert.True(float.IsFinite(v)));

        var docVecs = await embeddingProvider.GenerateBatchEmbeddingsAsync(
            [
                "Product: Evening Maxi Gown. Category: Eveningwear. Colors: Black. Description: Women smooth satin formal gown.",
                "Product: Cotton Crew T-Shirt. Category: T-Shirts. Colors: Cream. Description: Breathable cotton jersey casual tee."
            ],
            EmbeddingInputKind.Document);

        Assert.Equal(2, docVecs.Count);
        Assert.NotNull(docVecs[0]);
        Assert.NotNull(docVecs[1]);
        Assert.Equal(opts.Dimensions, docVecs[0]!.Length);
        Assert.Equal(opts.Dimensions, docVecs[1]!.Length);

        var simGown = Cosine(queryVec, docVecs[0]!);
        var simTee = Cosine(queryVec, docVecs[1]!);
        output.WriteLine($"Live Gemini ({opts.ModelVersionKey}) Cosine(AR party dress -> Gown)={simGown:F4}, (AR party dress -> T-Shirt)={simTee:F4}");
        Assert.True(simGown > simTee + 0.10, $"Expected gown similarity ({simGown:F4}) to clearly exceed t-shirt ({simTee:F4}).");
    }

    [LiveGeminiFact]
    public async Task Real_Elasticsearch_hybrid_search_serves_English_Arabic_and_Mixed_queries_with_constraints()
    {
        var config = BuildDevelopmentConfiguration();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(config);

        await using var provider = services.BuildServiceProvider();
        var searchService = provider.GetRequiredService<IProductSearchService>();
        Assert.True(searchService.IsEnabled);

        var queries = new (string Label, ProductSearch Search, string[] ExpectedHints)[]
        {
            ("EN Winter", new ProductSearch(PageSize: 5, Search: "Warm clothes for winter"), ["Jacket", "Rainwear"]),
            ("EN Party Dress", new ProductSearch(PageSize: 5, Search: "Elegant black dress for parties"), ["Eveningwear", "Gown", "Dress"]),
            ("EN Summer", new ProductSearch(PageSize: 5, Search: "Lightweight clothes for summer"), ["Shirt", "T-Shirt", "Dress"]),
            ("EN Rain", new ProductSearch(PageSize: 5, Search: "Waterproof coat for rain"), ["Rainwear", "Rain Jacket"]),
            ("AR Winter Jacket", new ProductSearch(PageSize: 5, Search: "جاكيت دافئ للبرد"), ["Jacket", "Rainwear"]),
            ("AR Party Dress", new ProductSearch(PageSize: 5, Search: "فستان أنيق للمناسبات"), ["Eveningwear", "Gown", "Dress"]),
            ("AR Black Dress", new ProductSearch(PageSize: 5, Search: "فستان أسود للمناسبات"), ["Eveningwear", "Gown", "Dress"]),
            ("AR Summer Clothes", new ProductSearch(PageSize: 5, Search: "ملابس صيفية خفيفة"), ["Shirt", "Dress", "Skirt", "Eveningwear"]),
            ("Mixed EN+AR Dress", new ProductSearch(PageSize: 5, Search: "فستان elegant للحفلات"), ["Eveningwear", "Gown", "Dress"]),
            ("Mixed EN+AR Jacket", new ProductSearch(PageSize: 5, Search: "جاكيت winter دافئ"), ["Jacket", "Rainwear"]),
            ("Exact SKU", new ProductSearch(PageSize: 5, Search: "NS-CLOTH-001"), ["T-Shirts"]),
            ("Price Constrained", new ProductSearch(PageSize: 10, Search: "dress under 1200"), ["Dress", "Tunic"]),
            ("Available Jackets", new ProductSearch(PageSize: 5, Search: "available winter jackets"), ["Jacket", "Rainwear"])
        };

        foreach (var (label, query, expectedHints) in queries)
        {
            var result = await searchService.SearchAsync(query);
            Assert.NotNull(result);
            Assert.True(result!.Items.Count > 0, $"Query '{label}' returned 0 results.");

            var topNames = string.Join(" | ", result.Items.Take(3).Select(i => $"{i.Name} [{i.CategoryName}] ({i.DiscountPrice ?? i.BasePrice:0})"));
            output.WriteLine($"[{label}] total={result.TotalCount} -> {topNames}");

            if (label == "Exact SKU")
            {
                Assert.Equal("NS-CLOTH-001", result.Items[0].SKU);
            }
            else if (label == "Price Constrained")
            {
                Assert.All(result.Items, item => Assert.True((item.DiscountPrice ?? item.BasePrice) <= 1200m));
            }
            else if (label == "Available Jackets")
            {
                Assert.All(result.Items, item => Assert.True(item.IsInStock));
            }
            else
            {
                Assert.Contains(result.Items.Take(5), item =>
                    expectedHints.Any(hint =>
                        (item.CategoryName?.Contains(hint, StringComparison.OrdinalIgnoreCase) ?? false) ||
                        item.Name.Contains(hint, StringComparison.OrdinalIgnoreCase)));
            }
        }
    }

    [LiveGeminiFact]
    public async Task Live_invalid_Google_key_degrades_gracefully_to_lexical_Elasticsearch_and_hash_sync_preserves_vectors()
    {
        // 1. Invalid Google API key -> must degrade cleanly to lexical Elasticsearch without throwing.
        var baseConfig = BuildDevelopmentConfiguration();
        var invalidKeyConfig = new ConfigurationBuilder()
            .AddConfiguration(baseConfig)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SemanticSearch:ApiKey"] = "invalid-key-for-fallback-test"
            })
            .Build();

        var fallbackServices = new ServiceCollection();
        fallbackServices.AddLogging();
        fallbackServices.AddCatalogApplication();
        fallbackServices.AddCatalogInfrastructure(invalidKeyConfig);

        await using (var fallbackProvider = fallbackServices.BuildServiceProvider())
        {
            var searchService = fallbackProvider.GetRequiredService<IProductSearchService>();
            var lexicalResult = await searchService.SearchAsync(new ProductSearch(PageSize: 5, Search: "Evening Maxi Gown"));
            Assert.NotNull(lexicalResult);
            Assert.NotEmpty(lexicalResult!.Items);
            Assert.All(lexicalResult.Items, item => Assert.Contains("Evening Maxi Gown", item.Name, StringComparison.OrdinalIgnoreCase));
            output.WriteLine($"Invalid-key lexical fallback succeeded: total={lexicalResult.TotalCount}, top={lexicalResult.Items[0].Name}");
        }

        // 2. SyncProductAsync on an unchanged product preserves its existing vector via partial update,
        //    and BackfillMissingOrStaleAsync confirms 0 missing/stale embeddings across all 99 active products.
        var validServices = new ServiceCollection();
        validServices.AddLogging();
        validServices.AddCatalogApplication();
        validServices.AddCatalogInfrastructure(baseConfig);

        await using var validProvider = validServices.BuildServiceProvider();
        await using var scope = validProvider.CreateAsyncScope();
        var source = scope.ServiceProvider.GetRequiredService<IProductSearchSource>();
        var synchronizer = scope.ServiceProvider.GetRequiredService<IProductSearchSynchronizer>();
        var backfill = scope.ServiceProvider.GetRequiredService<ProductEmbeddingBackfillProcessor>();

        var firstBatch = new List<ProductIndexDocument>();
        await foreach (var batch in source.StreamActiveBatchesAsync(5))
        {
            firstBatch.AddRange(batch);
            break;
        }
        Assert.NotEmpty(firstBatch);

        await synchronizer.SyncProductAsync(firstBatch[0].Id);
        var missingOrStale = await backfill.BackfillMissingOrStaleAsync(CancellationToken.None);
        Assert.Equal(0, missingOrStale);
        output.WriteLine($"Sync hash-preservation + 100% backfill coverage verified (missingOrStale={missingOrStale}).");
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (var i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            na += a[i] * a[i];
            nb += b[i] * b[i];
        }
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}
