using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;

namespace NorthStar.Infrastructure.Catalog.Search;

internal abstract class HttpEmbeddingProviderBase(
    IHttpClientFactory httpClientFactory,
    IOptions<SemanticSearchOptions> options,
    EmbeddingCircuitBreaker circuitBreaker,
    ILogger logger) : IEmbeddingProvider
{
    internal const string HttpClientName = "NorthStar.SemanticSearch.Embeddings";

    protected SemanticSearchOptions Options { get; } = options.Value;
    protected ILogger Logger { get; } = logger;
    protected HttpClient CreateHttpClient() => httpClientFactory.CreateClient(HttpClientName);

    public bool IsEnabled => Options.Enabled;
    public abstract string ProviderName { get; }
    public string ModelVersionKey => Options.ModelVersionKey;
    public int Dimensions => Options.Dimensions;

    public async Task<float[]?> GenerateEmbeddingAsync(
        string text,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default)
    {
        if (!Options.Enabled || string.IsNullOrWhiteSpace(text))
            return null;

        var batch = await GenerateBatchEmbeddingsAsync([text], inputKind, cancellationToken);
        return batch.Count > 0 ? batch[0] : null;
    }

    public async Task<IReadOnlyList<float[]?>> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
            return [];

        if (!Options.Enabled)
            return new float[texts.Count][];

        if (!circuitBreaker.TryEnter())
        {
            Logger.LogWarning(
                "Embedding circuit breaker is open for provider {Provider} ({Model}); skipping {Kind} embedding request.",
                ProviderName,
                Options.ModelVersionKey,
                inputKind);
            return new float[texts.Count][];
        }

        var timeout = inputKind == EmbeddingInputKind.Query
            ? TimeSpan.FromMilliseconds(Options.QueryTimeoutMilliseconds)
            : TimeSpan.FromSeconds(Options.IndexingTimeoutSeconds);

        var maxAttempts = inputKind == EmbeddingInputKind.Query
            ? 1 // Live search queries fail fast to keep search latency bounded and fall back to lexical search.
            : 1 + Math.Clamp(Options.MaxRetries, 0, 5);

        var stopwatch = Stopwatch.StartNew();

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);

            try
            {
                var client = httpClientFactory.CreateClient(HttpClientName);
                using var request = BuildRequest(texts, inputKind);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);

                if (response.IsSuccessStatusCode)
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                    var rawVectors = await ParseResponseAsync(stream, texts.Count, timeoutCts.Token);
                    var validated = ValidateBatch(rawVectors, texts.Count);
                    circuitBreaker.RecordSuccess();

                    Logger.LogDebug(
                        "Generated {Count} {Kind} embeddings via {Provider} ({Model}) in {ElapsedMs}ms.",
                        validated.Count(v => v is not null),
                        inputKind,
                        ProviderName,
                        Options.ModelVersionKey,
                        stopwatch.ElapsedMilliseconds);

                    return validated;
                }

                var isTransient = response.StatusCode is HttpStatusCode.TooManyRequests
                    or HttpStatusCode.RequestTimeout
                    or HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable
                    or HttpStatusCode.GatewayTimeout
                    or HttpStatusCode.InternalServerError;

                var bodySnippet = await ReadErrorSnippetAsync(response, timeoutCts.Token);
                Logger.LogWarning(
                    "Embedding provider {Provider} returned HTTP {StatusCode} on attempt {Attempt}/{MaxAttempts} for {Kind}: {Body}",
                    ProviderName,
                    (int)response.StatusCode,
                    attempt,
                    maxAttempts,
                    inputKind,
                    bodySnippet);

                if (isTransient && attempt < maxAttempts)
                {
                    await DelayBeforeRetryAsync(response.Headers.RetryAfter, attempt, cancellationToken);
                    continue;
                }

                RecordFailureAndLog(inputKind, $"HTTP {(int)response.StatusCode}");
                return new float[texts.Count][];
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                Logger.LogWarning(
                    "Embedding provider {Provider} timed out after {TimeoutMs}ms on attempt {Attempt}/{MaxAttempts} for {Kind}.",
                    ProviderName,
                    (int)timeout.TotalMilliseconds,
                    attempt,
                    maxAttempts,
                    inputKind);

                if (attempt < maxAttempts)
                {
                    await DelayBeforeRetryAsync(null, attempt, cancellationToken);
                    continue;
                }

                RecordFailureAndLog(inputKind, "Timeout");
                return new float[texts.Count][];
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException)
            {
                Logger.LogWarning(
                    ex,
                    "Embedding provider {Provider} transport/parse failure on attempt {Attempt}/{MaxAttempts} for {Kind}.",
                    ProviderName,
                    attempt,
                    maxAttempts,
                    inputKind);

                if (attempt < maxAttempts)
                {
                    await DelayBeforeRetryAsync(null, attempt, cancellationToken);
                    continue;
                }

                RecordFailureAndLog(inputKind, ex.GetType().Name);
                return new float[texts.Count][];
            }
        }

        return new float[texts.Count][];
    }

    protected abstract HttpRequestMessage BuildRequest(IReadOnlyList<string> texts, EmbeddingInputKind inputKind);

    protected abstract Task<float[]?[]> ParseResponseAsync(Stream contentStream, int expectedCount, CancellationToken cancellationToken);

    protected void ApplyBearerAuthIfConfigured(HttpRequestMessage request)
    {
        if (!string.IsNullOrWhiteSpace(Options.ApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Options.ApiKey.Trim());
        }
    }

    protected static StringContent CreateJsonContent(object payload) =>
        new(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

    private float[]?[] ValidateBatch(float[]?[] rawVectors, int expectedCount)
    {
        var result = new float[]?[expectedCount];
        var limit = Math.Min(rawVectors.Length, expectedCount);
        for (var i = 0; i < limit; i++)
        {
            var prepared = ProductEmbeddingTextBuilder.ValidateAndPrepareVector(
                rawVectors[i],
                Options.Dimensions,
                Options.Similarity);

            if (prepared is null && rawVectors[i] is not null)
            {
                Logger.LogWarning(
                    "Discarding embedding vector at index {Index}: expected {ExpectedDims} finite dimensions, got {ActualDims}.",
                    i,
                    Options.Dimensions,
                    rawVectors[i]!.Length);
            }

            result[i] = prepared;
        }

        return result;
    }

    private void RecordFailureAndLog(EmbeddingInputKind inputKind, string reason)
    {
        if (circuitBreaker.RecordFailure())
        {
            Logger.LogError(
                "Embedding circuit breaker OPENED for {OpenSeconds}s after consecutive failures (Provider={Provider}, Kind={Kind}, Reason={Reason}). Lexical fallback active.",
                Options.CircuitBreakerOpenSeconds,
                ProviderName,
                inputKind,
                reason);
        }
    }

    private static async Task DelayBeforeRetryAsync(
        RetryConditionHeaderValue? retryAfter,
        int attempt,
        CancellationToken cancellationToken)
    {
        TimeSpan delay;
        if (retryAfter?.Delta is { } delta && delta > TimeSpan.Zero)
        {
            delay = delta <= TimeSpan.FromSeconds(10) ? delta : TimeSpan.FromSeconds(10);
        }
        else
        {
            var baseMs = 250 * Math.Pow(2, attempt - 1);
            var jitterMs = Random.Shared.Next(0, 150);
            delay = TimeSpan.FromMilliseconds(Math.Min(baseMs + jitterMs, 5000));
        }

        await Task.Delay(delay, cancellationToken);
    }

    private static async Task<string> ReadErrorSnippetAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(body))
                return "<empty>";
            return body.Length <= 300 ? body : string.Concat(body.AsSpan(0, 300), "...");
        }
        catch
        {
            return "<unreadable>";
        }
    }
}

/// <summary>
/// OpenAI-compatible HTTP embedding adapter (/v1/embeddings).
/// Supports OpenAI, Azure OpenAI, Ollama (/v1), Hugging Face TEI, LiteLLM, and vLLM.
/// </summary>
internal sealed class OpenAiCompatibleEmbeddingProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<SemanticSearchOptions> options,
    EmbeddingCircuitBreaker circuitBreaker,
    ILogger<OpenAiCompatibleEmbeddingProvider> logger)
    : HttpEmbeddingProviderBase(httpClientFactory, options, circuitBreaker, logger)
{
    public override string ProviderName => SemanticEmbeddingProviders.OpenAiCompatible;

    protected override HttpRequestMessage BuildRequest(IReadOnlyList<string> texts, EmbeddingInputKind inputKind)
    {
        var baseUrl = Options.BaseUrl.TrimEnd('/');
        var endpoint = baseUrl.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/embeddings";

        var payload = new Dictionary<string, object>
        {
            ["model"] = Options.Model,
            ["input"] = texts
        };

        if (Options.SendDimensionsParameter && Options.Dimensions > 0)
        {
            payload["dimensions"] = Options.Dimensions;
        }

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = CreateJsonContent(payload)
        };
        ApplyBearerAuthIfConfigured(request);
        return request;
    }

    protected override async Task<float[]?[]> ParseResponseAsync(
        Stream contentStream,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(contentStream, cancellationToken: cancellationToken);
        var result = new float[expectedCount][];

        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return result;

        var fallbackIndex = 0;
        foreach (var item in data.EnumerateArray())
        {
            var index = item.TryGetProperty("index", out var idxProp) && idxProp.TryGetInt32(out var parsedIdx)
                ? parsedIdx
                : fallbackIndex;
            fallbackIndex++;

            if (index < 0 || index >= expectedCount)
                continue;

            if (item.TryGetProperty("embedding", out var embProp) && embProp.ValueKind == JsonValueKind.Array)
            {
                result[index] = ParseFloatArray(embProp);
            }
        }

        return result;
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

/// <summary>
/// Native Ollama HTTP embedding adapter (/api/embed) for self-hosted multilingual models such as BAAI/bge-m3.
/// </summary>
internal sealed class OllamaEmbeddingProvider(
    IHttpClientFactory httpClientFactory,
    IOptions<SemanticSearchOptions> options,
    EmbeddingCircuitBreaker circuitBreaker,
    ILogger<OllamaEmbeddingProvider> logger)
    : HttpEmbeddingProviderBase(httpClientFactory, options, circuitBreaker, logger)
{
    public override string ProviderName => SemanticEmbeddingProviders.Ollama;

    protected override HttpRequestMessage BuildRequest(IReadOnlyList<string> texts, EmbeddingInputKind inputKind)
    {
        var baseUrl = Options.BaseUrl.TrimEnd('/');
        var endpoint = baseUrl.EndsWith("/api/embed", StringComparison.OrdinalIgnoreCase)
            ? baseUrl
            : $"{baseUrl}/api/embed";

        var payload = new Dictionary<string, object>
        {
            ["model"] = Options.Model,
            ["input"] = texts
        };

        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = CreateJsonContent(payload)
        };
        ApplyBearerAuthIfConfigured(request);
        return request;
    }

    protected override async Task<float[]?[]> ParseResponseAsync(
        Stream contentStream,
        int expectedCount,
        CancellationToken cancellationToken)
    {
        using var document = await JsonDocument.ParseAsync(contentStream, cancellationToken: cancellationToken);
        var result = new float[expectedCount][];

        if (!document.RootElement.TryGetProperty("embeddings", out var embeddings) || embeddings.ValueKind != JsonValueKind.Array)
            return result;

        var i = 0;
        foreach (var item in embeddings.EnumerateArray())
        {
            if (i >= expectedCount)
                break;

            if (item.ValueKind == JsonValueKind.Array)
            {
                var len = item.GetArrayLength();
                var vec = new float[len];
                var j = 0;
                foreach (var val in item.EnumerateArray())
                {
                    vec[j++] = val.GetSingle();
                }
                result[i] = vec;
            }

            i++;
        }

        return result;
    }
}
