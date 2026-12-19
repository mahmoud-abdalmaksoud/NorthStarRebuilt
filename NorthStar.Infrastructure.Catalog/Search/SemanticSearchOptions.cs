using Microsoft.Extensions.Options;

namespace NorthStar.Infrastructure.Catalog.Search;

public static class SemanticEmbeddingProviders
{
    public const string OpenAiCompatible = "OpenAiCompatible";
    public const string Ollama = "Ollama";
    public const string Google = "Google";
    public const string GoogleGemini = "GoogleGemini";

    public static bool IsGoogle(string? provider) =>
        string.Equals(provider, Google, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, GoogleGemini, StringComparison.OrdinalIgnoreCase);

    public static bool IsSupported(string? provider) =>
        string.Equals(provider, OpenAiCompatible, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(provider, Ollama, StringComparison.OrdinalIgnoreCase) ||
        IsGoogle(provider);
}

public static class VectorSimilarityMetrics
{
    public const string Cosine = "cosine";
    public const string DotProduct = "dot_product";
    public const string L2Norm = "l2_norm";
}

public static class VectorIndexTypes
{
    public const string Int8Hnsw = "int8_hnsw";
    public const string BbqHnsw = "bbq_hnsw";
    public const string Hnsw = "hnsw";
}

public sealed class SemanticSearchOptions
{
    public const string SectionName = "SemanticSearch";

    public bool Enabled { get; set; }

    /// <summary>Embedding provider adapter: "OpenAiCompatible" (OpenAI, Azure OpenAI, TEI, vLLM, LiteLLM, Ollama /v1) or "Ollama" (/api/embed).</summary>
    public string Provider { get; set; } = SemanticEmbeddingProviders.OpenAiCompatible;

    /// <summary>Base URL of the embedding service (e.g. "https://api.openai.com/v1" or "http://ollama:11434").</summary>
    public string BaseUrl { get; set; } = "https://api.openai.com/v1";

    /// <summary>Optional API key loaded from environment variables / secret store (never commit secrets).</summary>
    public string? ApiKey { get; set; }

    /// <summary>Model identifier (e.g. "text-embedding-3-small", "text-embedding-3-large", "bge-m3").</summary>
    public string Model { get; set; } = "text-embedding-3-small";

    /// <summary>Expected vector dimensionality matching the Elasticsearch dense_vector mapping.</summary>
    public int Dimensions { get; set; } = 1024;

    /// <summary>When true, includes the "dimensions" parameter on OpenAI-compatible requests (Matryoshka MRL truncation).</summary>
    public bool SendDimensionsParameter { get; set; } = true;

    /// <summary>Elasticsearch dense_vector similarity metric: "cosine" (default), "dot_product", or "l2_norm".</summary>
    public string Similarity { get; set; } = VectorSimilarityMetrics.Cosine;

    /// <summary>Elasticsearch HNSW quantization type: "int8_hnsw" (4x memory reduction), "bbq_hnsw" (32x), or "hnsw".</summary>
    public string VectorIndexType { get; set; } = VectorIndexTypes.Int8Hnsw;

    public int HnswM { get; set; } = 16;
    public int HnswEfConstruction { get; set; } = 100;

    /// <summary>Optional prefix prepended to query text (for asymmetric models like Multilingual-E5 "query: ").</summary>
    public string? QueryPrefix { get; set; }

    /// <summary>Optional prefix prepended to document text (for asymmetric models like Multilingual-E5 "passage: ").</summary>
    public string? DocumentPrefix { get; set; }

    /// <summary>Strict timeout for live search query embedding calls so semantic latency never degrades search SLOs.</summary>
    public int QueryTimeoutMilliseconds { get; set; } = 1500;

    /// <summary>Timeout for batch indexing / backfill embedding calls.</summary>
    public int IndexingTimeoutSeconds { get; set; } = 30;

    public int MaxRetries { get; set; } = 2;
    public int CircuitBreakerFailureThreshold { get; set; } = 5;
    public int CircuitBreakerOpenSeconds { get; set; } = 30;

    // Hybrid Search & Weighted Reciprocal Rank Fusion (RRF) tuning
    public int RrfK { get; set; } = 60;
    public float LexicalWeight { get; set; } = 1.0f;
    public float SemanticWeight { get; set; } = 0.85f;
    public int KnnTopK { get; set; } = 50;
    public int KnnCandidates { get; set; } = 100;

    /// <summary>Minimum similarity floor (cosine [0..1]) required for semantic hits to prevent irrelevant tail noise.</summary>
    public float MinSimilarity { get; set; } = 0.55f;

    /// <summary>Maximum rank window considered during client-side RRF pagination.</summary>
    public int FusionWindowSize { get; set; } = 100;

    /// <summary>Enables lightweight deterministic EN/AR constraint extraction (price, availability, color, brand, SKU fast-path).</summary>
    public bool EnableQueryConstraintExtraction { get; set; } = true;

    /// <summary>Caches normalized query embeddings via HybridCache (L1 + Redis L2).</summary>
    public bool EnableQueryEmbeddingCache { get; set; } = true;

    // Background indexing & backfill lifecycle
    public int BatchSize { get; set; } = 32;
    public int BatchDelayMilliseconds { get; set; } = 150;
    public bool EnableBackgroundEmbeddingWorker { get; set; } = true;
    public int BackfillPollIntervalSeconds { get; set; } = 60;
    public int BackfillBatchSize { get; set; } = 32;

    /// <summary>Canonical model+dimension version key stored on each Elasticsearch document to guard against vector mismatch.</summary>
    public string ModelVersionKey => $"{Model.Trim()}:{Dimensions}";
}

internal sealed class SemanticSearchOptionsValidator : IValidateOptions<SemanticSearchOptions>
{
    public ValidateOptionsResult Validate(string? name, SemanticSearchOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var errors = new List<string>();

        if (options.Dimensions is < 64 or > 4096)
            errors.Add("SemanticSearch:Dimensions must be between 64 and 4096.");

        if (!IsSupportedSimilarity(options.Similarity))
            errors.Add("SemanticSearch:Similarity must be one of: cosine, dot_product, l2_norm.");

        if (!IsSupportedVectorIndexType(options.VectorIndexType))
            errors.Add("SemanticSearch:VectorIndexType must be one of: int8_hnsw, bbq_hnsw, hnsw.");

        if (options.HnswM is < 4 or > 64)
            errors.Add("SemanticSearch:HnswM must be between 4 and 64.");

        if (options.HnswEfConstruction is < 16 or > 512)
            errors.Add("SemanticSearch:HnswEfConstruction must be between 16 and 512.");

        if (!options.Enabled)
        {
            return errors.Count > 0 ? ValidateOptionsResult.Fail(errors) : ValidateOptionsResult.Success;
        }

        if (!SemanticEmbeddingProviders.IsSupported(options.Provider))
        {
            errors.Add("SemanticSearch:Provider must be 'Google', 'GoogleGemini', 'OpenAiCompatible', or 'Ollama'.");
        }

        if (SemanticEmbeddingProviders.IsGoogle(options.Provider) && string.IsNullOrWhiteSpace(options.ApiKey))
        {
            errors.Add("SemanticSearch API key is required for the Google provider. Configure SEMANTIC_SEARCH_API_KEY in User Secrets or environment variables.");
        }

        if (string.IsNullOrWhiteSpace(options.BaseUrl) || !Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("SemanticSearch:BaseUrl must be a valid absolute http or https URI when SemanticSearch is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.Model))
            errors.Add("SemanticSearch:Model is required when SemanticSearch is enabled.");

        if (options.QueryTimeoutMilliseconds is < 200 or > 15_000)
            errors.Add("SemanticSearch:QueryTimeoutMilliseconds must be between 200 and 15000.");

        if (options.IndexingTimeoutSeconds is < 5 or > 120)
            errors.Add("SemanticSearch:IndexingTimeoutSeconds must be between 5 and 120.");

        if (options.MaxRetries is < 0 or > 5)
            errors.Add("SemanticSearch:MaxRetries must be between 0 and 5.");

        if (options.CircuitBreakerFailureThreshold is < 1 or > 50)
            errors.Add("SemanticSearch:CircuitBreakerFailureThreshold must be between 1 and 50.");

        if (options.CircuitBreakerOpenSeconds is < 5 or > 600)
            errors.Add("SemanticSearch:CircuitBreakerOpenSeconds must be between 5 and 600.");

        if (options.RrfK is < 1 or > 200)
            errors.Add("SemanticSearch:RrfK must be between 1 and 200.");

        if (options.LexicalWeight < 0f || options.SemanticWeight < 0f || (options.LexicalWeight == 0f && options.SemanticWeight == 0f))
            errors.Add("SemanticSearch:LexicalWeight and SemanticWeight must be non-negative and not both zero.");

        if (options.KnnTopK is < 5 or > 500)
            errors.Add("SemanticSearch:KnnTopK must be between 5 and 500.");

        if (options.KnnCandidates < options.KnnTopK || options.KnnCandidates > 1000)
            errors.Add("SemanticSearch:KnnCandidates must be >= KnnTopK and <= 1000.");

        if (options.MinSimilarity is < 0f or > 1f)
            errors.Add("SemanticSearch:MinSimilarity must be between 0.0 and 1.0.");

        if (options.FusionWindowSize is < 20 or > 500)
            errors.Add("SemanticSearch:FusionWindowSize must be between 20 and 500.");

        if (options.BatchSize is < 1 or > 256)
            errors.Add("SemanticSearch:BatchSize must be between 1 and 256.");

        if (options.BatchDelayMilliseconds is < 0 or > 10_000)
            errors.Add("SemanticSearch:BatchDelayMilliseconds must be between 0 and 10000.");

        if (options.BackfillPollIntervalSeconds is < 5 or > 3600)
            errors.Add("SemanticSearch:BackfillPollIntervalSeconds must be between 5 and 3600.");

        if (options.BackfillBatchSize is < 1 or > 256)
            errors.Add("SemanticSearch:BackfillBatchSize must be between 1 and 256.");

        return errors.Count > 0 ? ValidateOptionsResult.Fail(errors) : ValidateOptionsResult.Success;
    }

    private static bool IsSupportedSimilarity(string? value) =>
        string.Equals(value, VectorSimilarityMetrics.Cosine, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, VectorSimilarityMetrics.DotProduct, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, VectorSimilarityMetrics.L2Norm, StringComparison.OrdinalIgnoreCase);

    private static bool IsSupportedVectorIndexType(string? value) =>
        string.Equals(value, VectorIndexTypes.Int8Hnsw, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, VectorIndexTypes.BbqHnsw, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(value, VectorIndexTypes.Hnsw, StringComparison.OrdinalIgnoreCase);
}
