using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

/// <summary>
/// Native Google Gemini Embedding API provider (v1beta REST API).
/// Uses :embedContent for single inputs and :batchEmbedContents for batches,
/// sends taskType (RETRIEVAL_DOCUMENT vs RETRIEVAL_QUERY) and outputDimensionality (MRL),
/// and authenticates strictly via the x-goog-api-key HTTP header (never in URLs or logs).
/// </summary>
internal sealed class GoogleGeminiEmbeddingProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<SemanticSearchOptions> options,
    EmbeddingCircuitBreaker circuitBreaker,
    ILogger<GoogleGeminiEmbeddingProvider> logger)
    : HttpEmbeddingProviderBase(httpClientFactory, options, circuitBreaker, logger)
{
    internal const string ApiKeyHeaderName = "x-goog-api-key";
    internal const int MaxGoogleBatchSize = 100;

    public override string ProviderName => SemanticEmbeddingProviders.Google;

    /// <summary>
    /// Verifies Google Gemini API authentication and model accessibility via metadata GET (0 tokens consumed).
    /// Never logs or returns API credentials.
    /// </summary>
    public async Task<bool> CheckConnectivityAsync(CancellationToken cancellationToken = default)
    {
        if (!Options.Enabled || string.IsNullOrWhiteSpace(Options.ApiKey))
            return false;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));

            var client = CreateHttpClient();
            var endpoint = $"{NormalizeBaseUrl(Options.BaseUrl)}/{NormalizeModelResourceName(Options.Model)}";
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            ApplyGoogleApiKeyHeader(request);

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Google Gemini connectivity check failed for model {Model}.", Options.Model);
            return false;
        }
    }

    protected override HttpRequestMessage BuildRequest(IReadOnlyList<string> texts, EmbeddingInputKind inputKind)
    {
        var baseUrl = NormalizeBaseUrl(Options.BaseUrl);
        var modelResource = NormalizeModelResourceName(Options.Model);
        var taskType = inputKind == EmbeddingInputKind.Query
            ? "RETRIEVAL_QUERY"
            : "RETRIEVAL_DOCUMENT";

        HttpRequestMessage request;
        if (texts.Count == 1)
        {
            var endpoint = $"{baseUrl}/{modelResource}:embedContent";
            var payload = BuildSingleEmbedPayload(modelResource, texts[0], taskType, includeModel: false);
            request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = CreateJsonContent(payload)
            };
        }
        else
        {
            var endpoint = $"{baseUrl}/{modelResource}:batchEmbedContents";
            var batchItems = new object[texts.Count];
            for (var i = 0; i < texts.Count; i++)
            {
                batchItems[i] = BuildSingleEmbedPayload(modelResource, texts[i], taskType, includeModel: true);
            }

            request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = CreateJsonContent(new { requests = batchItems })
            };
        }

        ApplyGoogleApiKeyHeader(request);
        return request;
    }

    protected override async Task<float[]?[]> ParseResponseAsync(
        Stream contentStream,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(contentStream, cancellationToken: cancellationToken);
        var root = document.RootElement;
        var result = new float[]?[expectedCount];

        // Single :embedContent response -> { "embedding": { "values": [ ... ] } }
        if (root.TryGetProperty("embedding", out var singleEmbedding)
            && singleEmbedding.ValueKind == JsonValueKind.Object
            && singleEmbedding.TryGetProperty("values", out var singleValues)
            && singleValues.ValueKind == JsonValueKind.Array)
        {
            if (expectedCount > 0)
                result[0] = ParseFloatArray(singleValues);
            return result;
        }

        // Batch :batchEmbedContents response -> { "embeddings": [ { "values": [ ... ] }, ... ] }
        if (root.TryGetProperty("embeddings", out var batchEmbeddings)
            && batchEmbeddings.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in batchEmbeddings.EnumerateArray())
            {
                if (index >= expectedCount)
                    break;

                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("values", out var values)
                    && values.ValueKind == JsonValueKind.Array)
                {
                    result[index] = ParseFloatArray(values);
                }

                index++;
            }
        }

        return result;
    }

    private Dictionary<string, object> BuildSingleEmbedPayload(
        string modelResource,
        string text,
        string taskType,
        bool includeModel)
    {
        var payload = new Dictionary<string, object>
        {
            ["content"] = new
            {
                parts = new[] { new { text } }
            },
            ["taskType"] = taskType
        };

        if (includeModel)
        {
            payload["model"] = modelResource;
        }

        if (Options.SendDimensionsParameter && Options.Dimensions > 0)
        {
            payload["outputDimensionality"] = Options.Dimensions;
        }

        return payload;
    }

    private void ApplyGoogleApiKeyHeader(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(Options.ApiKey))
        {
            request.Headers.TryAddWithoutValidation(ApiKeyHeaderName, Options.ApiKey.Trim());
        }
    }

    internal static string NormalizeBaseUrl(string baseUrl)
    {
        var trimmed = baseUrl.Trim().TrimEnd('/');
        if (trimmed.EndsWith("/openai", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^"/openai".Length];
        return trimmed;
    }

    internal static string NormalizeModelResourceName(string model)
    {
        var trimmed = model.Trim();
        return trimmed.StartsWith("models/", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : $"models/{trimmed}";
    }

    private static float[] ParseFloatArray(JsonElement arrayElement)
    {
        var count = arrayElement.GetArrayLength();
        var values = new float[count];
        var i = 0;
        foreach (var element in arrayElement.EnumerateArray())
        {
            values[i++] = element.GetSingle();
        }
        return values;
    }
}
