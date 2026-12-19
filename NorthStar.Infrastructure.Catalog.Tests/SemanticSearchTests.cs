using System.Net;
using System.Text;
using System.Text.Json;
using Elastic.Clients.Elasticsearch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Caching;
using NorthStar.Infrastructure.Catalog.Search;
using Xunit;

namespace NorthStar.Infrastructure.Catalog.Tests;

public sealed class SemanticSearchTests
{
    [Fact]
    public void Options_validator_accepts_defaults_and_rejects_invalid_semantic_configuration()
    {
        var validator = new SemanticSearchOptionsValidator();

        Assert.True(validator.Validate(null, new SemanticSearchOptions()).Succeeded);

        var enabledValid = new SemanticSearchOptions
        {
            Enabled = true,
            Provider = SemanticEmbeddingProviders.OpenAiCompatible,
            BaseUrl = "https://api.openai.com/v1",
            Model = "text-embedding-3-small",
            Dimensions = 1024
        };
        Assert.True(validator.Validate(null, enabledValid).Succeeded);

        var invalid = new SemanticSearchOptions
        {
            Enabled = true,
            Provider = "UnknownProvider",
            BaseUrl = "not-a-uri",
            Model = "",
            Dimensions = 16,
            Similarity = "euclidean",
            VectorIndexType = "unknown_hnsw",
            KnnTopK = 100,
            KnnCandidates = 50,
            MinSimilarity = 1.5f
        };

        var result = validator.Validate(null, invalid);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Dimensions", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("Provider", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("BaseUrl", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("Model", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("KnnCandidates", StringComparison.Ordinal));
    }

    [Fact]
    public void Embedding_text_builder_includes_semantic_fields_excludes_operational_fields_and_keeps_stable_hash()
    {
        var baseDoc = CreateSampleProduct(
            name: "Nile Thread Classic Winter Jacket",
            description: "Warm wool outerwear designed for cold weather.",
            sku: "NS-CLOTH-001",
            basePrice: 1799m,
            discountPrice: null,
            isInStock: true,
            brandName: "Nile Thread",
            categoryName: "Jackets",
            parentCategoryName: "Outerwear",
            colors: ["Black", "Navy"],
            sizes: ["S", "M", "L"]);

        var text1 = ProductEmbeddingTextBuilder.BuildDocumentText(baseDoc);
        Assert.Contains("Product: Nile Thread Classic Winter Jacket", text1, StringComparison.Ordinal);
        Assert.Contains("Category: Outerwear > Jackets", text1, StringComparison.Ordinal);
        Assert.Contains("Brand: Nile Thread", text1, StringComparison.Ordinal);
        Assert.Contains("Colors: Black, Navy", text1, StringComparison.Ordinal);
        Assert.Contains("Description: Warm wool outerwear designed for cold weather.", text1, StringComparison.Ordinal);

        // Operational / exact-match fields must NOT pollute the semantic vector text.
        Assert.DoesNotContain("NS-CLOTH-001", text1, StringComparison.Ordinal);
        Assert.DoesNotContain("1799", text1, StringComparison.Ordinal);

        // Mutating price, discount, stock, sizes, rating, version, or image keeps the exact same content hash.
        var operationalEdit = baseDoc with
        {
            BasePrice = 1999m,
            DiscountPrice = 1599m,
            IsInStock = false,
            Sizes = ["XL"],
            AverageRating = 4.9m,
            Version = "v2",
            MainImageUrl = "https://example.com/new.jpg"
        };

        var text2 = ProductEmbeddingTextBuilder.BuildDocumentText(operationalEdit);
        var hash1 = ProductEmbeddingTextBuilder.ComputeContentHash("text-embedding-3-small:1024", text1);
        var hash2 = ProductEmbeddingTextBuilder.ComputeContentHash("text-embedding-3-small:1024", text2);
        Assert.Equal(hash1, hash2);

        // Changing description changes the hash (triggers re-embedding).
        var semanticEdit = baseDoc with { Description = "Lightweight breathable cotton summer shirt." };
        var hash3 = ProductEmbeddingTextBuilder.ComputeContentHash(
            "text-embedding-3-small:1024",
            ProductEmbeddingTextBuilder.BuildDocumentText(semanticEdit));
        Assert.NotEqual(hash1, hash3);
    }

    [Fact]
    public void Embedding_text_builder_normalizes_arabic_diacritics_and_validates_vectors()
    {
        var normalized = ProductEmbeddingTextBuilder.NormalizeText("  فُسْتَانٌ  أَسْوَدُ  لِلسَّهَرَاتِـــ  ");
        Assert.Equal("فستان أسود للسهرات", normalized);

        // Invalid dimensions, NaN, zero-norm rejected.
        Assert.Null(ProductEmbeddingTextBuilder.ValidateAndPrepareVector([1f, 2f], 4, VectorSimilarityMetrics.Cosine));
        Assert.Null(ProductEmbeddingTextBuilder.ValidateAndPrepareVector([float.NaN, 1f], 2, VectorSimilarityMetrics.Cosine));
        Assert.Null(ProductEmbeddingTextBuilder.ValidateAndPrepareVector([0f, 0f], 2, VectorSimilarityMetrics.Cosine));

        // dot_product unit-normalizes vector to length 1.0.
        var unit = ProductEmbeddingTextBuilder.ValidateAndPrepareVector([3f, 4f], 2, VectorSimilarityMetrics.DotProduct);
        Assert.NotNull(unit);
        Assert.Equal(0.6f, unit![0], precision: 5);
        Assert.Equal(0.8f, unit[1], precision: 5);
    }

    [Theory]
    [InlineData("shoes under $100", null, 100, false, null, "English")]
    [InlineData("black leather jacket between 500 and 1500 egp", 500, 1500, false, "black", "English")]
    [InlineData("available winter jackets over 800", 800, null, true, null, "English")]
    [InlineData("فستان أسود للسهرات اقل من 2000 جنيه", null, 2000, false, "black", "Arabic")]
    [InlineData("جاكيت شتوي متوفر تحت ١٥٠٠", null, 1500, true, null, "Arabic")]
    [InlineData("black فستان للمناسبات", null, null, false, "black", "Mixed")]
    public void Query_analyzer_extracts_multilingual_constraints_conservatively(
        string query,
        int? expectedMin,
        int? expectedMax,
        bool expectedInStock,
        string? expectedColorHint,
        string expectedLanguage)
    {
        var analyzed = SearchQueryAnalyzer.Analyze(new ProductSearch(Search: query), enableConstraintExtraction: true);

        Assert.False(analyzed.IsLikelySku);
        Assert.Equal(Enum.Parse<QueryLanguage>(expectedLanguage), analyzed.Language);
        Assert.Equal(expectedMin.HasValue ? (decimal)expectedMin.Value : null, analyzed.EffectiveMinPrice);
        Assert.Equal(expectedMax.HasValue ? (decimal)expectedMax.Value : null, analyzed.EffectiveMaxPrice);
        Assert.Equal(expectedInStock, analyzed.EffectiveInStockOnly);
        Assert.Equal(expectedColorHint, analyzed.ExtractedColorHint);
        Assert.Null(analyzed.ExplicitColorFilter);
    }

    [Fact]
    public void Query_analyzer_detects_sku_fast_path_and_never_overrides_explicit_api_filters()
    {
        var skuAnalyzed = SearchQueryAnalyzer.Analyze(new ProductSearch(Search: "NS-CLOTH-042"), enableConstraintExtraction: true);
        Assert.True(skuAnalyzed.IsLikelySku);

        var explicitSearch = new ProductSearch(
            Search: "black jacket under $500",
            MaxPrice: 250m,
            InStockOnly: false,
            Color: "Navy");

        var analyzed = SearchQueryAnalyzer.Analyze(explicitSearch, enableConstraintExtraction: true);
        Assert.Equal(250m, analyzed.EffectiveMaxPrice);
        Assert.False(analyzed.EffectiveInStockOnly);
        Assert.Equal("navy", analyzed.ExplicitColorFilter);
        Assert.Null(analyzed.ExtractedColorHint);
    }

    [Fact]
    public void Weighted_rrf_boosts_consensus_hits_pins_exact_sku_and_prioritizes_color_alignment()
    {
        var idExactSku = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var idBoth = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var idLexOnly = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var idSemColor = Guid.Parse("00000000-0000-0000-0000-000000000004");
        var idSemPlain = Guid.Parse("00000000-0000-0000-0000-000000000005");

        var lexical = new[]
        {
            new RankedSearchCandidate<string>(idLexOnly, "LexOnly", 12.0, false),
            new RankedSearchCandidate<string>(idBoth, "Both", 10.0, false),
            new RankedSearchCandidate<string>(idExactSku, "ExactSku", 9.0, false, IsExactSkuMatch: true)
        };

        var semantic = new[]
        {
            new RankedSearchCandidate<string>(idSemPlain, "SemPlain", 0.92, false),
            new RankedSearchCandidate<string>(idBoth, "Both", 0.88, false),
            new RankedSearchCandidate<string>(idSemColor, "SemColor", 0.86, false, MatchesColorHint: true)
        };

        var fused = HybridRankFusion.Fuse(lexical, semantic, rrfK: 60, lexicalWeight: 1.0f, semanticWeight: 0.85f, pinExactSkuMatches: true);

        Assert.Equal(idExactSku, fused[0].Id);
        Assert.Equal(idBoth, fused[1].Id);
        Assert.Equal(HybridMatchOrigin.Both, fused[1].Origin);
        Assert.True(fused.ToList().FindIndex(x => x.Id == idSemColor) < fused.ToList().FindIndex(x => x.Id == idSemPlain));
    }

    [Fact]
    public async Task OpenAi_compatible_provider_sends_expected_payload_reorders_by_index_and_retries_429()
    {
        var attempts = 0;
        string? capturedBody = null;
        string? capturedAuth = null;

        var handler = new StubHttpMessageHandler((req, _) =>
        {
            attempts++;
            capturedAuth = req.Headers.Authorization?.ToString();
            capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();

            if (attempts == 1)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                {
                    Content = new StringContent("""{"error":"rate_limited"}""", Encoding.UTF8, "application/json")
                });
            }

            // Return index 1 before index 0 to verify deterministic index alignment.
            const string json = """
                {
                  "data": [
                    { "index": 1, "embedding": [0.0, 1.0, 0.0, 0.0] },
                    { "index": 0, "embedding": [1.0, 0.0, 0.0, 0.0] }
                  ]
                }
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        });

        var options = Options.Create(new SemanticSearchOptions
        {
            Enabled = true,
            Provider = SemanticEmbeddingProviders.OpenAiCompatible,
            BaseUrl = "https://api.openai.com/v1",
            ApiKey = "test-secret-key",
            Model = "text-embedding-3-small",
            Dimensions = 4,
            SendDimensionsParameter = true,
            MaxRetries = 2
        });

        var provider = new OpenAiCompatibleEmbeddingProvider(
            new StubHttpClientFactory(handler),
            options,
            new EmbeddingCircuitBreaker(options),
            NullLogger<OpenAiCompatibleEmbeddingProvider>.Instance);

        var vectors = await provider.GenerateBatchEmbeddingsAsync(["first", "second"], EmbeddingInputKind.Document);

        Assert.Equal(2, attempts);
        Assert.Equal("Bearer test-secret-key", capturedAuth);
        Assert.Contains("\"dimensions\":4", capturedBody!, StringComparison.Ordinal);
        Assert.Equal(2, vectors.Count);
        Assert.Equal(1.0f, vectors[0]![0]);
        Assert.Equal(1.0f, vectors[1]![1]);
    }

    [Fact]
    public async Task Ollama_provider_parses_embed_response_and_circuit_breaker_opens_after_failures()
    {
        var callCount = 0;
        var handler = new StubHttpMessageHandler((_, _) =>
        {
            callCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        });

        var options = Options.Create(new SemanticSearchOptions
        {
            Enabled = true,
            Provider = SemanticEmbeddingProviders.Ollama,
            BaseUrl = "http://127.0.0.1:11434",
            Model = "bge-m3",
            Dimensions = 4,
            MaxRetries = 0,
            CircuitBreakerFailureThreshold = 2,
            CircuitBreakerOpenSeconds = 60
        });

        var breaker = new EmbeddingCircuitBreaker(options);
        var provider = new OllamaEmbeddingProvider(
            new StubHttpClientFactory(handler),
            options,
            breaker,
            NullLogger<OllamaEmbeddingProvider>.Instance);

        Assert.Null(await provider.GenerateEmbeddingAsync("warm winter coat", EmbeddingInputKind.Query));
        Assert.False(breaker.IsOpen);
        Assert.Null(await provider.GenerateEmbeddingAsync("warm winter coat", EmbeddingInputKind.Query));
        Assert.True(breaker.IsOpen);

        // Next call is short-circuited without making any HTTP call.
        Assert.Null(await provider.GenerateEmbeddingAsync("warm winter coat", EmbeddingInputKind.Query));
        Assert.Equal(2, callCount);
    }

    [Fact]
    public async Task Query_embedding_cache_reuses_cached_vectors_and_never_caches_failures()
    {
        var provider = new CountingEmbeddingProvider([0.2f, 0.4f, 0.6f, 0.8f]);
        var cache = new InMemoryTestApplicationCache();
        var options = Options.Create(new SemanticSearchOptions
        {
            Enabled = true,
            Model = "bge-m3",
            Dimensions = 4,
            EnableQueryEmbeddingCache = true
        });

        var service = new CachedQueryEmbeddingService(provider, options, cache);

        var first = await service.GetQueryEmbeddingAsync("  Warm   Winter Jacket ");
        var second = await service.GetQueryEmbeddingAsync("warm winter jacket");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Equal(1, provider.CallCount);
        Assert.Equal(first, second);

        // Failures must NOT be cached.
        var failingProvider = new CountingEmbeddingProvider(null);
        var failingService = new CachedQueryEmbeddingService(failingProvider, options, cache);
        Assert.Null(await failingService.GetQueryEmbeddingAsync("missing vector query"));
        Assert.Null(await failingService.GetQueryEmbeddingAsync("missing vector query"));
        Assert.Equal(2, failingProvider.CallCount);
    }

    [Fact]
    public void Index_definition_includes_dense_vector_int8_hnsw_and_preserves_existing_lexical_mapping()
    {
        var esOptions = Options.Create(new ElasticsearchOptions { Enabled = true });
        var semanticOptions = Options.Create(new SemanticSearchOptions
        {
            Enabled = true,
            Dimensions = 1024,
            Similarity = VectorSimilarityMetrics.Cosine,
            VectorIndexType = VectorIndexTypes.Int8Hnsw,
            HnswM = 16,
            HnswEfConstruction = 100
        });

        var client = new ElasticsearchClient(new ElasticsearchClientSettings(new Uri("http://127.0.0.1:9200")));
        var indexer = new ElasticsearchProductIndexer(
            client,
            new EmptyProductSearchSource(),
            esOptions,
            semanticOptions,
            NullEmbeddingProvider.Instance,
            NullLogger<ElasticsearchProductIndexer>.Instance);

        var json = JsonSerializer.Serialize(indexer.BuildIndexDefinition());
        using var doc = JsonDocument.Parse(json);
        var mappings = doc.RootElement.GetProperty("mappings");
        Assert.Equal("strict", mappings.GetProperty("dynamic").GetString());

        var props = mappings.GetProperty("properties");
        Assert.True(props.TryGetProperty("name", out _));
        Assert.True(props.TryGetProperty("sku", out _));
        Assert.True(props.TryGetProperty("description", out _));
        Assert.True(props.TryGetProperty("parentCategoryName", out _));
        Assert.True(props.TryGetProperty("embeddingModel", out _));
        Assert.True(props.TryGetProperty("embeddingContentHash", out _));
        Assert.True(props.TryGetProperty("embeddedAt", out _));

        var embedding = props.GetProperty("embedding");
        Assert.Equal("dense_vector", embedding.GetProperty("type").GetString());
        Assert.Equal(1024, embedding.GetProperty("dims").GetInt32());
        Assert.True(embedding.GetProperty("index").GetBoolean());
        Assert.Equal("cosine", embedding.GetProperty("similarity").GetString());
        Assert.Equal("int8_hnsw", embedding.GetProperty("index_options").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Google_gemini_provider_uses_native_endpoints_task_types_header_auth_and_does_not_retry_permanent_401()
    {
        var requests = new List<(string Url, string? ApiKeyHeader, string Body)>();
        var handler = new StubHttpMessageHandler((req, _) =>
        {
            var url = req.RequestUri!.ToString();
            var header = req.Headers.TryGetValues(GoogleGeminiEmbeddingProvider.ApiKeyHeaderName, out var vals)
                ? vals.FirstOrDefault()
                : null;
            var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            requests.Add((url, header, body));

            if (url.Contains(":embedContent", StringComparison.Ordinal))
            {
                const string singleJson = """{"embedding":{"values":[0.1,0.2,0.3,0.4]}}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(singleJson, Encoding.UTF8, "application/json")
                });
            }

            if (url.Contains(":batchEmbedContents", StringComparison.Ordinal))
            {
                const string batchJson = """{"embeddings":[{"values":[0.5,0.5,0.5,0.5]},{"values":[0.2,0.4,0.6,0.8]}]}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(batchJson, Encoding.UTF8, "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        });

        var options = Options.Create(new SemanticSearchOptions
        {
            Enabled = true,
            Provider = SemanticEmbeddingProviders.Google,
            BaseUrl = "https://generativelanguage.googleapis.com/v1beta",
            ApiKey = "unit-test-placeholder",
            Model = "gemini-embedding-2",
            Dimensions = 4,
            SendDimensionsParameter = true,
            MaxRetries = 2
        });

        var provider = new GoogleGeminiEmbeddingProvider(
            new StubHttpClientFactory(handler),
            options,
            new EmbeddingCircuitBreaker(options),
            NullLogger<GoogleGeminiEmbeddingProvider>.Instance);

        var queryVec = await provider.GenerateEmbeddingAsync("warm winter jacket", EmbeddingInputKind.Query);
        Assert.NotNull(queryVec);
        Assert.Equal(4, queryVec!.Length);

        var docVecs = await provider.GenerateBatchEmbeddingsAsync(["doc one", "doc two"], EmbeddingInputKind.Document);
        Assert.Equal(2, docVecs.Count);
        Assert.NotNull(docVecs[0]);
        Assert.NotNull(docVecs[1]);

        Assert.True(await provider.CheckConnectivityAsync());

        // Verify query call used :embedContent + RETRIEVAL_QUERY + x-goog-api-key header (never in URL).
        Assert.EndsWith("/models/gemini-embedding-2:embedContent", requests[0].Url, StringComparison.Ordinal);
        Assert.DoesNotContain("unit-test-placeholder", requests[0].Url, StringComparison.Ordinal);
        Assert.Equal("unit-test-placeholder", requests[0].ApiKeyHeader);
        Assert.Contains("\"taskType\":\"RETRIEVAL_QUERY\"", requests[0].Body, StringComparison.Ordinal);
        Assert.Contains("\"outputDimensionality\":4", requests[0].Body, StringComparison.Ordinal);

        // Verify batch call used :batchEmbedContents + RETRIEVAL_DOCUMENT.
        Assert.EndsWith("/models/gemini-embedding-2:batchEmbedContents", requests[1].Url, StringComparison.Ordinal);
        Assert.Contains("\"taskType\":\"RETRIEVAL_DOCUMENT\"", requests[1].Body, StringComparison.Ordinal);
        Assert.Contains("\"model\":\"models/gemini-embedding-2\"", requests[1].Body, StringComparison.Ordinal);

        // Verify permanent 401 authentication failure is NOT retried even on Document batches.
        var authAttempts = 0;
        var unauthorizedHandler = new StubHttpMessageHandler((_, _) =>
        {
            authAttempts++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        });
        var unauthorizedProvider = new GoogleGeminiEmbeddingProvider(
            new StubHttpClientFactory(unauthorizedHandler),
            options,
            new EmbeddingCircuitBreaker(options),
            NullLogger<GoogleGeminiEmbeddingProvider>.Instance);

        var failed = await unauthorizedProvider.GenerateBatchEmbeddingsAsync(["doc one", "doc two"], EmbeddingInputKind.Document);
        Assert.Equal(1, authAttempts);
        Assert.All(failed, v => Assert.Null(v));
    }

    [Fact]
    public void Di_composition_binds_SEMANTIC_SEARCH_API_KEY_to_GoogleGeminiEmbeddingProvider()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = InfrastructureTests.UnreachableConnection,
            ["Elasticsearch:Enabled"] = "true",
            ["Elasticsearch:Url"] = "http://127.0.0.1:9200",
            ["SemanticSearch:Enabled"] = "true",
            ["SemanticSearch:Provider"] = "Google",
            ["SemanticSearch:BaseUrl"] = "https://generativelanguage.googleapis.com/v1beta",
            ["SemanticSearch:Model"] = "gemini-embedding-2",
            ["SemanticSearch:Dimensions"] = "768",
            ["SEMANTIC_SEARCH_API_KEY"] = "mapped-from-user-secrets-placeholder"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var embeddingProvider = provider.GetRequiredService<IEmbeddingProvider>();
        var boundOptions = provider.GetRequiredService<IOptions<SemanticSearchOptions>>().Value;

        Assert.True(embeddingProvider.IsEnabled);
        Assert.Equal(SemanticEmbeddingProviders.Google, embeddingProvider.ProviderName);
        Assert.Equal("gemini-embedding-2:768", embeddingProvider.ModelVersionKey);
        Assert.False(string.IsNullOrWhiteSpace(boundOptions.ApiKey));
    }

    [Fact]
    public void Di_composition_registers_semantic_and_elasticsearch_services_with_valid_scopes()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = InfrastructureTests.UnreachableConnection,
            ["Elasticsearch:Enabled"] = "true",
            ["Elasticsearch:Url"] = "http://127.0.0.1:9200",
            ["SemanticSearch:Enabled"] = "true",
            ["SemanticSearch:Provider"] = "Ollama",
            ["SemanticSearch:BaseUrl"] = "http://127.0.0.1:11434",
            ["SemanticSearch:Model"] = "bge-m3",
            ["SemanticSearch:Dimensions"] = "1024"
        }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(configuration);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        var embeddingProvider = provider.GetRequiredService<IEmbeddingProvider>();
        Assert.True(embeddingProvider.IsEnabled);
        Assert.Equal(SemanticEmbeddingProviders.Ollama, embeddingProvider.ProviderName);
        Assert.Equal("bge-m3:1024", embeddingProvider.ModelVersionKey);

        using var scope = provider.CreateScope();
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IProductSearchService>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IProductSearchIndexer>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IProductSearchSynchronizer>());
    }

    private static ProductIndexDocument CreateSampleProduct(
        string name,
        string description,
        string sku,
        decimal basePrice,
        decimal? discountPrice,
        bool isInStock,
        string? brandName,
        string? categoryName,
        string? parentCategoryName,
        IReadOnlyList<string> colors,
        IReadOnlyList<string> sizes) =>
        new(
            Guid.NewGuid(),
            name,
            description,
            sku,
            basePrice,
            discountPrice,
            IsActive: true,
            IsFeatured: false,
            AverageRating: 4.5m,
            Version: "v1",
            BrandId: Guid.NewGuid(),
            BrandName: brandName,
            CategoryId: Guid.NewGuid(),
            CategoryName: categoryName,
            CreatedAt: DateTime.UtcNow,
            DeletedAt: null,
            MainImageUrl: "https://example.com/p.jpg",
            IsInStock: isInStock,
            Sizes: sizes,
            Colors: colors,
            ParentCategoryName: parentCategoryName);

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CountingEmbeddingProvider(float[]? vectorToReturn) : IEmbeddingProvider
    {
        public int CallCount { get; private set; }
        public bool IsEnabled => true;
        public string ProviderName => "Test";
        public string ModelVersionKey => "bge-m3:4";
        public int Dimensions => 4;

        public Task<float[]?> GenerateEmbeddingAsync(string text, EmbeddingInputKind inputKind, CancellationToken cancellationToken = default)
        {
            CallCount++;
            return Task.FromResult(vectorToReturn);
        }

        public Task<IReadOnlyList<float[]?>> GenerateBatchEmbeddingsAsync(IReadOnlyList<string> texts, EmbeddingInputKind inputKind, CancellationToken cancellationToken = default)
        {
            CallCount++;
            IReadOnlyList<float[]?> results = texts.Select(_ => vectorToReturn).ToArray();
            return Task.FromResult(results);
        }
    }

    private sealed class InMemoryTestApplicationCache : IApplicationCache
    {
        private readonly Dictionary<string, object> _store = new(StringComparer.Ordinal);

        public async Task<Result<T>> GetOrCreateResultAsync<T>(
            CacheExecutionContext context,
            Func<CancellationToken, Task<Result<T>>> origin,
            CancellationToken cancellationToken)
        {
            if (_store.TryGetValue(context.Key, out var cached))
                return Result<T>.Success((T)cached);

            var result = await origin(cancellationToken);
            if (result.IsSuccess)
                _store[context.Key] = result.Value!;

            return result;
        }

        public Task RemoveAsync(string key, string module, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByTagAsync(string tag, string module, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByTagsAsync(IEnumerable<string> tags, string module, string reason, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class EmptyProductSearchSource : IProductSearchSource
    {
        public Task<IReadOnlyList<ProductIndexDocument>> GetAllActiveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ProductIndexDocument>>([]);

        public async IAsyncEnumerable<IReadOnlyList<ProductIndexDocument>> StreamActiveBatchesAsync(
            int batchSize,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<ProductIndexDocument?> GetActiveByIdAsync(Guid productId, CancellationToken cancellationToken = default) =>
            Task.FromResult<ProductIndexDocument?>(null);

        public Task<IReadOnlyList<Guid>> GetActiveIdsByCategoryAsync(Guid categoryId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Guid>>([]);
    }
}
