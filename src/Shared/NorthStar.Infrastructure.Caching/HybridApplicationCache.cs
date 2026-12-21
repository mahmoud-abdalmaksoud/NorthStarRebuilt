using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Caching;
using NorthStar.Infrastructure.Caching.Configuration;
using NorthStar.Infrastructure.Caching.Diagnostics;
using StackExchange.Redis;

namespace NorthStar.Infrastructure.Caching;

/// <summary>
/// Production implementation of <see cref="IApplicationCache"/> built on Microsoft's official
/// <see cref="HybridCache"/> (L1 in-memory + L2 Redis), with verifiable EventSource-backed
/// source attribution, low-cardinality metrics, and resilient error handling.
/// </summary>
internal sealed class HybridApplicationCache(
    HybridCache hybridCache,
    IOptionsMonitor<CachingOptions> optionsMonitor,
    HybridCacheEventSourceListener eventSourceListener,
    CacheMetrics metrics,
    IRedisAvailabilityTracker redisAvailability,
    ILogger<HybridApplicationCache> logger,
    IHttpContextAccessor? httpContextAccessor = null) : IApplicationCache
{
    public async Task<Result<T>> GetOrCreateResultAsync<T>(
        CacheExecutionContext context,
        Func<CancellationToken, Task<Result<T>>> origin,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(origin);

        var options = optionsMonitor.CurrentValue;
        var instance = options.ResolveApplicationInstance();
        var (traceId, requestId) = GetRequestIdentifiers();

        // 1. Intentional bypass (global caching disabled or per-query cardinality/policy bypass).
        if (!options.Enabled || context.BypassCache)
        {
            var reason = !options.Enabled ? "global_caching_disabled" : "query_policy_bypass";
            var startTs = Stopwatch.GetTimestamp();
            var originResult = await origin(cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;

            metrics.RecordOriginExecution(context.Module, context.Operation, elapsedMs);
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.CacheBypass, CacheSources.SqlServer, elapsedMs);

            if (options.EnableDiagnostics)
            {
                logger.LogCacheBypass(
                    CacheOutcomes.CacheBypass,
                    CacheLevels.Origin,
                    context.Module,
                    context.Operation,
                    context.Key,
                    reason,
                    elapsedMs,
                    traceId,
                    requestId,
                    instance);
            }

            return originResult;
        }

        // Key-length guard: fall back directly to origin if a key exceeds HybridCache's configured limit.
        if (string.IsNullOrWhiteSpace(context.Key) || context.Key.Length > options.MaximumKeyLength)
        {
            var startTs = Stopwatch.GetTimestamp();
            var originResult = await origin(cancellationToken);
            var elapsedMs = Stopwatch.GetElapsedTime(startTs).TotalMilliseconds;

            metrics.RecordOriginExecution(context.Module, context.Operation, elapsedMs);
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.CacheBypass, CacheSources.SqlServer, elapsedMs);

            if (options.EnableDiagnostics)
            {
                logger.LogCacheBypass(
                    CacheOutcomes.CacheBypass,
                    CacheLevels.Origin,
                    context.Module,
                    context.Operation,
                    SanitizeKey(context.Key),
                    "key_length_exceeded",
                    elapsedMs,
                    traceId,
                    requestId,
                    instance);
            }

            return originResult;
        }

        if (options.EnableDiagnostics)
        {
            logger.LogCacheRequestStarted(
                context.Module,
                context.Operation,
                context.Key,
                traceId,
                requestId,
                instance);
        }

        var (distributedExp, localExp) = options.ResolveExpiration(context.PolicyName);
        var entryOptions = new HybridCacheEntryOptions
        {
            Expiration = distributedExp,
            LocalCacheExpiration = localExp
        };

        var totalStartTs = Stopwatch.GetTimestamp();

        using var listenerScope = HybridCacheEventSourceListener.ActiveCacheListenerScope.Push(eventSourceListener.InstanceToken);
        using var observationScope = HybridCacheObservationContext.Push(out var observation);

        var state = new FactoryState<T>(
            origin,
            context,
            observation,
            metrics,
            logger,
            options.EnableDiagnostics,
            traceId,
            requestId,
            instance);

        try
        {
            var cachedValue = await hybridCache.GetOrCreateAsync(
                context.Key,
                state,
                static async (s, ct) =>
                {
                    s.Observation.OriginFactoryExecuted = true;

                    if (s.EnableDiagnostics)
                    {
                        s.Logger.LogCacheMiss(
                            CacheOutcomes.CacheMiss,
                            CacheLevels.None,
                            s.Context.Module,
                            s.Context.Operation,
                            s.Context.Key,
                            s.TraceId,
                            s.RequestId,
                            s.ApplicationInstance);
                    }

                    var originStartTs = Stopwatch.GetTimestamp();
                    var result = await s.Origin(ct);
                    var originElapsedMs = Stopwatch.GetElapsedTime(originStartTs).TotalMilliseconds;
                    s.Observation.OriginDurationMs = originElapsedMs;

                    s.Metrics.RecordOriginExecution(s.Context.Module, s.Context.Operation, originElapsedMs);

                    if (s.EnableDiagnostics)
                    {
                        s.Logger.LogOriginFetch(
                            CacheSources.SqlServer,
                            CacheOutcomes.DatabaseFetch,
                            CacheLevels.Origin,
                            s.Context.Module,
                            s.Context.Operation,
                            s.Context.Key,
                            originElapsedMs,
                            s.TraceId,
                            s.RequestId,
                            s.ApplicationInstance);
                    }

                    if (!result.IsSuccess)
                    {
                        // Prevent HybridCache from caching error / NotFound responses while preserving stampede coalescing.
                        throw new NonSuccessResultException<T>(result);
                    }

                    return result.Value;
                },
                entryOptions,
                context.Tags,
                cancellationToken);

            var totalElapsedMs = Stopwatch.GetElapsedTime(totalStartTs).TotalMilliseconds;
            RecordAndLogVerifiedOutcome(context, observation, totalElapsedMs, options.EnableDiagnostics, traceId, requestId, instance);

            return Result<T>.Success(cachedValue);
        }
        catch (NonSuccessResultException<T> nonSuccess)
        {
            var totalElapsedMs = Stopwatch.GetElapsedTime(totalStartTs).TotalMilliseconds;
            if (observation.OriginFactoryExecuted)
            {
                metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.CacheMiss, CacheSources.SqlServer, totalElapsedMs);
            }
            else if (observation.SawStampedeJoin)
            {
                metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.StampedeJoin, CacheSources.StampedeLeader, totalElapsedMs);
                if (options.EnableDiagnostics)
                {
                    logger.LogStampedeJoin(
                        CacheSources.StampedeLeader,
                        CacheOutcomes.StampedeJoin,
                        CacheLevels.None,
                        context.Module,
                        context.Operation,
                        context.Key,
                        totalElapsedMs,
                        traceId,
                        requestId,
                        instance);
                }
            }
            else
            {
                metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.SourceUnknown, CacheSources.Unknown, totalElapsedMs);
            }

            return nonSuccess.Result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Never suppress caller cancellation or log it as a cache error.
            throw;
        }
        catch (Exception ex) when (!observation.OriginFactoryExecuted && IsRecoverableCacheException(ex))
        {
            // HybridCache handles most Redis backend errors internally (calling the origin factory once).
            // This fallback only runs if a cache/serialization error occurred BEFORE the origin factory ever executed,
            // guaranteeing we never execute the origin factory twice.
            var errorKind = ClassifyCacheException(ex);
            metrics.RecordError(context.Module, context.Operation, errorKind);
            logger.LogCacheOperationError(
                ex,
                CacheOutcomes.CacheError,
                context.Module,
                context.Operation,
                context.Key,
                errorKind,
                instance);

            var originStartTs = Stopwatch.GetTimestamp();
            var fallbackResult = await origin(cancellationToken);
            var originElapsedMs = Stopwatch.GetElapsedTime(originStartTs).TotalMilliseconds;

            metrics.RecordOriginExecution(context.Module, context.Operation, originElapsedMs);
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.CacheMiss, CacheSources.SqlServer, Stopwatch.GetElapsedTime(totalStartTs).TotalMilliseconds);

            if (options.EnableDiagnostics)
            {
                logger.LogOriginFetch(
                    CacheSources.SqlServer,
                    CacheOutcomes.DatabaseFetch,
                    CacheLevels.Origin,
                    context.Module,
                    context.Operation,
                    context.Key,
                    originElapsedMs,
                    traceId,
                    requestId,
                    instance);
            }

            return fallbackResult;
        }
    }

    public async Task RemoveAsync(
        string key,
        string module,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled || string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var instance = options.ResolveApplicationInstance();
        using var listenerScope = HybridCacheEventSourceListener.ActiveCacheListenerScope.Push(eventSourceListener.InstanceToken);

        try
        {
            await hybridCache.RemoveAsync(key, cancellationToken);
            metrics.RecordInvalidation(module, reason);
            logger.LogCacheInvalidated(CacheOutcomes.CacheInvalidated, module, reason, key, instance);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableCacheException(ex))
        {
            var errorKind = ClassifyCacheException(ex);
            metrics.RecordError(module, "RemoveAsync", errorKind);
            logger.LogCacheOperationError(ex, CacheOutcomes.CacheError, module, "RemoveAsync", key, errorKind, instance);
        }
    }

    public async Task RemoveByTagAsync(
        string tag,
        string module,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled || string.IsNullOrWhiteSpace(tag))
        {
            return;
        }

        var instance = options.ResolveApplicationInstance();
        using var listenerScope = HybridCacheEventSourceListener.ActiveCacheListenerScope.Push(eventSourceListener.InstanceToken);

        try
        {
            await hybridCache.RemoveByTagAsync(tag, cancellationToken);
            metrics.RecordInvalidation(module, reason);
            logger.LogCacheInvalidated(CacheOutcomes.CacheInvalidated, module, reason, $"tag:{tag}", instance);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableCacheException(ex))
        {
            var errorKind = ClassifyCacheException(ex);
            metrics.RecordError(module, "RemoveByTagAsync", errorKind);
            logger.LogCacheOperationError(ex, CacheOutcomes.CacheError, module, "RemoveByTagAsync", $"tag:{tag}", errorKind, instance);
        }
    }

    public async Task RemoveByTagsAsync(
        IEnumerable<string> tags,
        string module,
        string reason,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tags);

        var options = optionsMonitor.CurrentValue;
        if (!options.Enabled)
        {
            return;
        }

        var distinctTags = tags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (distinctTags.Length == 0)
        {
            return;
        }

        var instance = options.ResolveApplicationInstance();
        using var listenerScope = HybridCacheEventSourceListener.ActiveCacheListenerScope.Push(eventSourceListener.InstanceToken);

        try
        {
            await hybridCache.RemoveByTagAsync(distinctTags, cancellationToken);
            metrics.RecordInvalidation(module, reason);
            logger.LogCacheInvalidated(
                CacheOutcomes.CacheInvalidated,
                module,
                reason,
                $"tags:[{string.Join(",", distinctTags)}]",
                instance);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (IsRecoverableCacheException(ex))
        {
            var errorKind = ClassifyCacheException(ex);
            metrics.RecordError(module, "RemoveByTagsAsync", errorKind);
            logger.LogCacheOperationError(
                ex,
                CacheOutcomes.CacheError,
                module,
                "RemoveByTagsAsync",
                $"tags:[{string.Join(",", distinctTags)}]",
                errorKind,
                instance);
        }
    }

    private void RecordAndLogVerifiedOutcome(
        CacheExecutionContext context,
        HybridCacheObservationContext observation,
        double totalElapsedMs,
        bool enableDiagnostics,
        string? traceId,
        string? requestId,
        string instance)
    {
        // Priority 1: Direct origin factory execution (100% verifiable via state passed into factory).
        if (observation.OriginFactoryExecuted)
        {
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.CacheMiss, CacheSources.SqlServer, totalElapsedMs);
            return;
        }

        // Priority 2: Official HybridCache EventSource LocalCacheHit on this request's execution context.
        if (observation.SawLocalCacheHit)
        {
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.L1Hit, CacheSources.L1Memory, totalElapsedMs);
            if (enableDiagnostics)
            {
                logger.LogCacheHit(
                    CacheSources.L1Memory,
                    CacheOutcomes.L1Hit,
                    CacheLevels.L1,
                    context.Module,
                    context.Operation,
                    context.Key,
                    totalElapsedMs,
                    traceId,
                    requestId,
                    instance);
            }
            return;
        }

        // Priority 3: Official HybridCache EventSource StampedeJoin on this request's execution context.
        if (observation.SawStampedeJoin)
        {
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.StampedeJoin, CacheSources.StampedeLeader, totalElapsedMs);
            if (enableDiagnostics)
            {
                logger.LogStampedeJoin(
                    CacheSources.StampedeLeader,
                    CacheOutcomes.StampedeJoin,
                    CacheLevels.None,
                    context.Module,
                    context.Operation,
                    context.Key,
                    totalElapsedMs,
                    traceId,
                    requestId,
                    instance);
            }
            return;
        }

        // Priority 4: Official HybridCache EventSource DistributedCacheHit on this request's execution context
        // (emitted by HybridCache ONLY after Redis data passed TTL, tag-invalidation, and deserialization checks).
        if (observation.SawDistributedCacheHit)
        {
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.L2Hit, CacheSources.L2Redis, totalElapsedMs);
            if (enableDiagnostics)
            {
                logger.LogCacheHit(
                    CacheSources.L2Redis,
                    CacheOutcomes.L2Hit,
                    CacheLevels.L2,
                    context.Module,
                    context.Operation,
                    context.Key,
                    totalElapsedMs,
                    traceId,
                    requestId,
                    instance);
            }
            return;
        }

        // Priority 5: Deterministic elimination when EventSource confirmed LocalCacheMiss on the leader
        // (no StampedeJoin, no origin execution, Redis L2 configured, no DistributedCacheMiss/failure).
        // This handles the case where HybridCache dispatches the L2 background task without flowing ExecutionContext.
        if (observation.SawLocalCacheMiss &&
            !observation.SawStampedeJoin &&
            !observation.OriginFactoryExecuted &&
            !observation.SawDistributedCacheMiss &&
            !observation.SawDistributedCacheFailed &&
            redisAvailability.IsConfigured)
        {
            metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.L2Hit, CacheSources.L2Redis, totalElapsedMs);
            if (enableDiagnostics)
            {
                logger.LogCacheHit(
                    CacheSources.L2Redis,
                    CacheOutcomes.L2Hit,
                    CacheLevels.L2,
                    context.Module,
                    context.Operation,
                    context.Key,
                    totalElapsedMs,
                    traceId,
                    requestId,
                    instance);
            }
            return;
        }

        // Fallback: Never fabricate or guess a source when instrumentation cannot prove it.
        metrics.RecordRequest(context.Module, context.Operation, CacheOutcomes.SourceUnknown, CacheSources.Unknown, totalElapsedMs);
        if (enableDiagnostics)
        {
            logger.LogSourceUnknown(
                CacheSources.Unknown,
                CacheOutcomes.SourceUnknown,
                CacheLevels.None,
                context.Module,
                context.Operation,
                context.Key,
                totalElapsedMs,
                traceId,
                requestId,
                instance);
        }
    }

    private (string? TraceId, string? RequestId) GetRequestIdentifiers()
    {
        var httpContext = httpContextAccessor?.HttpContext;
        var traceId = Activity.Current?.TraceId.ToString() ?? httpContext?.TraceIdentifier;
        var requestId = httpContext?.TraceIdentifier;
        return (traceId, requestId);
    }

    private static bool IsRecoverableCacheException(Exception exception) =>
        ObservingDistributedCache.IsRedisInfrastructureFailure(exception)
        || exception is JsonException
        || exception is NotSupportedException;

    private static string ClassifyCacheException(Exception exception) => exception switch
    {
        JsonException or NotSupportedException => "serialization_failure",
        _ => ObservingDistributedCache.ClassifyRedisError(exception)
    };

    private static string SanitizeKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return "<empty>";
        return key.Length <= 160 ? key : string.Concat(key.AsSpan(0, 160), "...");
    }

    private sealed record FactoryState<T>(
        Func<CancellationToken, Task<Result<T>>> Origin,
        CacheExecutionContext Context,
        HybridCacheObservationContext Observation,
        CacheMetrics Metrics,
        ILogger Logger,
        bool EnableDiagnostics,
        string? TraceId,
        string? RequestId,
        string ApplicationInstance);

    private sealed class NonSuccessResultException<T>(Result<T> result) : Exception
    {
        public Result<T> Result { get; } = result;
    }
}
