namespace NorthStar.Application.Common.Caching;

/// <summary>
/// Explicit opt-in contract for MediatR queries eligible for application-level hybrid caching.
/// Queries that do not implement this interface are never cached by <see cref="CachingBehavior{TRequest, TResponse}"/>.
/// </summary>
public interface ICacheableQuery
{
    /// <summary>Owning module name (for example, "Catalog") used for structured logging and metrics.</summary>
    string CacheModule { get; }

    /// <summary>Logical query operation name (for example, "GetProduct") used for structured logging and metrics.</summary>
    string CacheOperation { get; }

    /// <summary>Named expiration policy resolved from caching configuration.</summary>
    string CachePolicy { get; }

    /// <summary>Deterministic, collision-resistant cache key owned by the module (without Redis instance prefix).</summary>
    string CacheKey { get; }

    /// <summary>Tags associated with the entry for grouped invalidation.</summary>
    IReadOnlyCollection<string> CacheTags { get; }

    /// <summary>When true, intentionally bypasses cache read and write for this execution.</summary>
    bool BypassCache => false;
}

public sealed record CacheExecutionContext(
    string Module,
    string Operation,
    string PolicyName,
    string Key,
    IReadOnlyCollection<string> Tags,
    bool BypassCache = false);

/// <summary>
/// Application-layer caching abstraction. Implementations live in Infrastructure and handle
/// L1/L2 hybrid caching, stampede protection, observability, and tag invalidation.
/// </summary>
public interface IApplicationCache
{
    Task<Result<T>> GetOrCreateResultAsync<T>(
        CacheExecutionContext context,
        Func<CancellationToken, Task<Result<T>>> origin,
        CancellationToken cancellationToken);

    Task RemoveAsync(
        string key,
        string module,
        string reason,
        CancellationToken cancellationToken = default);

    Task RemoveByTagAsync(
        string tag,
        string module,
        string reason,
        CancellationToken cancellationToken = default);

    Task RemoveByTagsAsync(
        IEnumerable<string> tags,
        string module,
        string reason,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Safe no-op cache fallback used when caching infrastructure is not registered (for example, isolated unit tests).
/// </summary>
public sealed class NullApplicationCache : IApplicationCache
{
    public static NullApplicationCache Instance { get; } = new();

    private NullApplicationCache()
    {
    }

    public Task<Result<T>> GetOrCreateResultAsync<T>(
        CacheExecutionContext context,
        Func<CancellationToken, Task<Result<T>>> origin,
        CancellationToken cancellationToken) =>
        origin(cancellationToken);

    public Task RemoveAsync(string key, string module, string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RemoveByTagAsync(string tag, string module, string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task RemoveByTagsAsync(IEnumerable<string> tags, string module, string reason, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
