namespace NorthStar.Application.Catalog.Abstractions;

public enum EmbeddingInputKind
{
    Document = 0,
    Query = 1
}

public sealed record EmbeddingVector(
    float[] Values,
    string ModelVersionKey,
    int Dimensions);

/// <summary>
/// Provider-agnostic text embedding generation abstraction.
/// Implementations live in Infrastructure and handle provider HTTP protocols, timeouts, retries, and circuit breaking.
/// </summary>
public interface IEmbeddingProvider
{
    bool IsEnabled { get; }

    string ProviderName { get; }

    string ModelVersionKey { get; }

    int Dimensions { get; }

    Task<float[]?> GenerateEmbeddingAsync(
        string text,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<float[]?>> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default);
}

public sealed class NullEmbeddingProvider : IEmbeddingProvider
{
    public static NullEmbeddingProvider Instance { get; } = new();

    private NullEmbeddingProvider()
    {
    }

    public bool IsEnabled => false;
    public string ProviderName => "Disabled";
    public string ModelVersionKey => string.Empty;
    public int Dimensions => 0;

    public Task<float[]?> GenerateEmbeddingAsync(
        string text,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<float[]?>(null);

    public Task<IReadOnlyList<float[]?>> GenerateBatchEmbeddingsAsync(
        IReadOnlyList<string> texts,
        EmbeddingInputKind inputKind,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<float[]?>>(new float[texts.Count][]);
}
