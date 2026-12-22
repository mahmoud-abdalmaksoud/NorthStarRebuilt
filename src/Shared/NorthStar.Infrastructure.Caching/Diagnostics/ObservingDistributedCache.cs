using System.Buffers;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace NorthStar.Infrastructure.Caching.Diagnostics;

/// <summary>
/// Transparent decorator around the configured <see cref="IDistributedCache"/> (Redis) that preserves
/// the full <see cref="IBufferDistributedCache"/> zero-allocation contract used by HybridCache while
/// tracking Redis availability, recording L2 infrastructure errors, and never issuing extra network calls.
/// Does NOT classify a Redis read as an L2 hit on its own; HybridCache may still reject expired,
/// tag-invalidated, or undeserializable payloads.
/// </summary>
internal sealed class ObservingDistributedCache(
    IDistributedCache inner,
    IRedisAvailabilityTracker availability,
    CacheMetrics metrics,
    ILogger<ObservingDistributedCache> logger,
    string applicationInstance) : IBufferDistributedCache
{
    private const string HybridCacheTagKeyPrefix = "__MSFT_HCT__";
    private readonly IBufferDistributedCache? _bufferInner = inner as IBufferDistributedCache;

    public byte[]? Get(string key) => ExecuteSync("Get", key, () => inner.Get(key), suppressTagReadFailure: true, fallbackValue: null);

    public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
        ExecuteAsync("GetAsync", key, () => inner.GetAsync(key, token), token, suppressTagReadFailure: true, fallbackValue: null);

    public void Set(string key, byte[] value, DistributedCacheEntryOptions options) =>
        ExecuteSync("Set", key, () => inner.Set(key, value, options));

    public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
        ExecuteAsync("SetAsync", key, () => inner.SetAsync(key, value, options, token), token);

    public void Refresh(string key) => ExecuteSync("Refresh", key, () => inner.Refresh(key));

    public Task RefreshAsync(string key, CancellationToken token = default) =>
        ExecuteAsync("RefreshAsync", key, () => inner.RefreshAsync(key, token), token);

    public void Remove(string key) => ExecuteSync("Remove", key, () => inner.Remove(key));

    public Task RemoveAsync(string key, CancellationToken token = default) =>
        ExecuteAsync("RemoveAsync", key, () => inner.RemoveAsync(key, token), token);

    public bool TryGet(string key, IBufferWriter<byte> destination)
    {
        if (_bufferInner is not null)
        {
            return ExecuteSync("TryGet", key, () => _bufferInner.TryGet(key, destination), suppressTagReadFailure: true, fallbackValue: false);
        }

        var bytes = Get(key);
        if (bytes is null) return false;
        destination.Write(bytes);
        return true;
    }

    public async ValueTask<bool> TryGetAsync(string key, IBufferWriter<byte> destination, CancellationToken token = default)
    {
        if (_bufferInner is not null)
        {
            return await ExecuteValueTaskAsync("TryGetAsync", key, () => _bufferInner.TryGetAsync(key, destination, token), token, suppressTagReadFailure: true, fallbackValue: false);
        }

        var bytes = await GetAsync(key, token);
        if (bytes is null) return false;
        destination.Write(bytes);
        return true;
    }

    public void Set(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions options)
    {
        if (_bufferInner is not null)
        {
            ExecuteSync("SetBuffer", key, () => _bufferInner.Set(key, value, options));
            return;
        }

        Set(key, value.ToArray(), options);
    }

    public ValueTask SetAsync(string key, ReadOnlySequence<byte> value, DistributedCacheEntryOptions options, CancellationToken token = default)
    {
        if (_bufferInner is not null)
        {
            return ExecuteValueTaskAsync("SetBufferAsync", key, () => _bufferInner.SetAsync(key, value, options, token), token);
        }

        return new ValueTask(SetAsync(key, value.ToArray(), options, token));
    }

    private T ExecuteSync<T>(string operation, string key, Func<T> action, bool suppressTagReadFailure = false, T fallbackValue = default!)
    {
        try
        {
            var result = action();
            availability.MarkAvailable();
            return result;
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            if (suppressTagReadFailure && IsHybridCacheTagKey(key))
            {
                return fallbackValue;
            }
            throw;
        }
    }

    private void ExecuteSync(string operation, string key, Action action)
    {
        try
        {
            action();
            availability.MarkAvailable();
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            throw;
        }
    }

    private async Task<T> ExecuteAsync<T>(string operation, string key, Func<Task<T>> action, CancellationToken token, bool suppressTagReadFailure = false, T fallbackValue = default!)
    {
        try
        {
            var result = await action();
            availability.MarkAvailable();
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            if (suppressTagReadFailure && IsHybridCacheTagKey(key))
            {
                return fallbackValue;
            }
            throw;
        }
    }

    private async Task ExecuteAsync(string operation, string key, Func<Task> action, CancellationToken token)
    {
        try
        {
            await action();
            availability.MarkAvailable();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            throw;
        }
    }

    private async ValueTask<T> ExecuteValueTaskAsync<T>(string operation, string key, Func<ValueTask<T>> action, CancellationToken token, bool suppressTagReadFailure = false, T fallbackValue = default!)
    {
        try
        {
            var result = await action();
            availability.MarkAvailable();
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            if (suppressTagReadFailure && IsHybridCacheTagKey(key))
            {
                return fallbackValue;
            }
            throw;
        }
    }

    private async ValueTask ExecuteValueTaskAsync(string operation, string key, Func<ValueTask> action, CancellationToken token)
    {
        try
        {
            await action();
            availability.MarkAvailable();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRedisInfrastructureFailure(ex))
        {
            RecordRedisFailure(operation, key, ex);
            throw;
        }
    }

    private void RecordRedisFailure(string operation, string key, Exception exception)
    {
        availability.MarkUnavailable();
        var errorKind = ClassifyRedisError(exception);
        HybridCacheObservationContext.Current?.MarkDistributedCacheFailed(errorKind);
        metrics.RecordError("Redis", operation, errorKind);
        logger.LogRedisUnavailable(
            exception,
            CacheOutcomes.CacheError,
            CacheLevels.L2,
            operation,
            SanitizeKeyForLog(key),
            errorKind,
            applicationInstance);
    }

    private static bool IsHybridCacheTagKey(string key) =>
        !string.IsNullOrEmpty(key) && key.StartsWith(HybridCacheTagKeyPrefix, StringComparison.Ordinal);

    internal static bool IsRedisInfrastructureFailure(Exception exception) =>
        exception is RedisConnectionException
            or RedisTimeoutException
            or RedisServerException
            or RedisException
            or TimeoutException;

    internal static string ClassifyRedisError(Exception exception) => exception switch
    {
        RedisTimeoutException or TimeoutException => "redis_timeout",
        RedisConnectionException => "redis_connection_failure",
        RedisServerException => "redis_server_error",
        RedisException => "redis_error",
        _ => "cache_error"
    };

    private static string SanitizeKeyForLog(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        return key.Length <= 160 ? key : string.Concat(key.AsSpan(0, 160), "...");
    }
}
