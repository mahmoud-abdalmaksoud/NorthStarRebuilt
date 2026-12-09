using Microsoft.Extensions.Logging;

namespace NorthStar.Infrastructure.Caching.Diagnostics;

/// <summary>
/// Source-generated structured log messages for hybrid caching.
/// Uses structured message templates (never string interpolation) and never logs payloads, tokens, or credentials.
/// </summary>
internal static partial class CacheLogMessages
{
    [LoggerMessage(
        EventId = 6100,
        Level = LogLevel.Information,
        Message = "Hybrid caching initialized | Enabled={Enabled} | RedisEnabled={RedisEnabled} | InstanceName={InstanceName} | DefaultLocalExpiration={LocalExpiration} | DefaultDistributedExpiration={DistributedExpiration} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCachingInitialized(
        this ILogger logger,
        bool enabled,
        bool redisEnabled,
        string instanceName,
        TimeSpan localExpiration,
        TimeSpan distributedExpiration,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6101,
        Level = LogLevel.Debug,
        Message = "Cache request started | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheRequestStarted(
        this ILogger logger,
        string module,
        string operation,
        string cacheKey,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6102,
        Level = LogLevel.Debug,
        Message = "Cache hit | Source={CacheSource} | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | DurationMs={ElapsedMilliseconds} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheHit(
        this ILogger logger,
        string cacheSource,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        double elapsedMilliseconds,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6103,
        Level = LogLevel.Debug,
        Message = "Cache miss | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheMiss(
        this ILogger logger,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6104,
        Level = LogLevel.Debug,
        Message = "Origin fetch | Source={CacheSource} | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | DurationMs={ElapsedMilliseconds} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogOriginFetch(
        this ILogger logger,
        string cacheSource,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        double elapsedMilliseconds,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6105,
        Level = LogLevel.Debug,
        Message = "Concurrent cache population joined | Source={CacheSource} | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | DurationMs={ElapsedMilliseconds} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogStampedeJoin(
        this ILogger logger,
        string cacheSource,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        double elapsedMilliseconds,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6106,
        Level = LogLevel.Debug,
        Message = "Cache bypass | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | Reason={Reason} | DurationMs={ElapsedMilliseconds} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheBypass(
        this ILogger logger,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        string reason,
        double elapsedMilliseconds,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6107,
        Level = LogLevel.Debug,
        Message = "Cache outcome undetermined | Source={CacheSource} | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | DurationMs={ElapsedMilliseconds} | TraceId={TraceId} | RequestId={RequestId} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogSourceUnknown(
        this ILogger logger,
        string cacheSource,
        string cacheOutcome,
        string cacheLevel,
        string module,
        string operation,
        string cacheKey,
        double elapsedMilliseconds,
        string? traceId,
        string? requestId,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6108,
        Level = LogLevel.Information,
        Message = "Cache invalidated | Outcome={CacheOutcome} | Module={Module} | Reason={Reason} | Target={CacheKey} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheInvalidated(
        this ILogger logger,
        string cacheOutcome,
        string module,
        string reason,
        string cacheKey,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6109,
        Level = LogLevel.Warning,
        Message = "Redis unavailable | Outcome={CacheOutcome} | CacheLevel={CacheLevel} | Operation={Operation} | CacheKey={CacheKey} | ErrorKind={ErrorKind} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogRedisUnavailable(
        this ILogger logger,
        Exception exception,
        string cacheOutcome,
        string cacheLevel,
        string operation,
        string cacheKey,
        string errorKind,
        string applicationInstance);

    [LoggerMessage(
        EventId = 6110,
        Level = LogLevel.Warning,
        Message = "Cache operation failed | Outcome={CacheOutcome} | Module={Module} | Operation={Operation} | CacheKey={CacheKey} | ErrorKind={ErrorKind} | ApplicationInstance={ApplicationInstance}")]
    public static partial void LogCacheOperationError(
        this ILogger logger,
        Exception exception,
        string cacheOutcome,
        string module,
        string operation,
        string cacheKey,
        string errorKind,
        string applicationInstance);
}
