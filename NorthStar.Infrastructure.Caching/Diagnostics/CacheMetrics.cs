using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace NorthStar.Infrastructure.Caching.Diagnostics;

public sealed record CacheMetricsSnapshot(
    long TotalRequests,
    long L1Hits,
    long L2Hits,
    long Misses,
    long OriginExecutions,
    long StampedeJoins,
    long Bypasses,
    long Errors,
    long Invalidations,
    long SourceUnknowns,
    double HitRatio,
    bool RedisAvailable,
    long EventSourceLocalHits,
    long EventSourceLocalMisses,
    long EventSourceDistributedHits,
    long EventSourceDistributedMisses,
    long EventSourceDistributedFailures,
    long EventSourceStampedeJoins,
    long EventSourceTagInvalidations);

/// <summary>
/// Tracks atomic Redis availability state updated by both live distributed cache operations and health probes.
/// </summary>
public interface IRedisAvailabilityTracker
{
    bool IsConfigured { get; }
    bool IsAvailable { get; }
    DateTimeOffset? LastFailureUtc { get; }
    void MarkAvailable();
    void MarkUnavailable();
}

internal sealed class RedisAvailabilityTracker : IRedisAvailabilityTracker
{
    private int _available;
    private long _lastFailureTicks;

    public RedisAvailabilityTracker(bool isConfigured)
    {
        IsConfigured = isConfigured;
        _available = isConfigured ? 1 : 0;
    }

    public bool IsConfigured { get; }
    public bool IsAvailable => Volatile.Read(ref _available) == 1;

    public DateTimeOffset? LastFailureUtc
    {
        get
        {
            var ticks = Volatile.Read(ref _lastFailureTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    public void MarkAvailable() => Interlocked.Exchange(ref _available, 1);

    public void MarkUnavailable()
    {
        Interlocked.Exchange(ref _available, 0);
        Interlocked.Exchange(ref _lastFailureTicks, DateTimeOffset.UtcNow.Ticks);
    }
}

/// <summary>
/// Low-cardinality cache metrics exposed via <see cref="Meter"/> ("NorthStar.Caching").
/// Avoids high-cardinality labels (never attaches raw product IDs, user IDs, or full cache keys).
/// </summary>
public sealed class CacheMetrics : IDisposable
{
    public const string MeterName = "NorthStar.Caching";

    private readonly Meter _meter;
    private readonly IRedisAvailabilityTracker _redisAvailability;

    private readonly Counter<long> _requestsCounter;
    private readonly Counter<long> _l1HitsCounter;
    private readonly Counter<long> _l2HitsCounter;
    private readonly Counter<long> _missesCounter;
    private readonly Counter<long> _originExecutionsCounter;
    private readonly Counter<long> _stampedeJoinsCounter;
    private readonly Counter<long> _errorsCounter;
    private readonly Counter<long> _invalidationsCounter;
    private readonly Histogram<double> _operationDurationMs;
    private readonly Histogram<double> _originDurationMs;

    private long _totalRequests;
    private long _l1Hits;
    private long _l2Hits;
    private long _misses;
    private long _originExecutions;
    private long _stampedeJoins;
    private long _bypasses;
    private long _errors;
    private long _invalidations;
    private long _sourceUnknowns;

    // Aggregate counters populated directly from Microsoft.Extensions.Caching.Hybrid EventSource.
    private long _esLocalHits;
    private long _esLocalMisses;
    private long _esDistributedHits;
    private long _esDistributedMisses;
    private long _esDistributedFailures;
    private long _esStampedeJoins;
    private long _esTagInvalidations;

    public CacheMetrics(IRedisAvailabilityTracker redisAvailability)
    {
        _redisAvailability = redisAvailability;
        _meter = new Meter(MeterName, "1.0.0");

        _requestsCounter = _meter.CreateCounter<long>(
            "northstar.cache.requests",
            unit: "{request}",
            description: "Total logical cache requests (counted once per request, never double-counted across L1/L2).");

        _l1HitsCounter = _meter.CreateCounter<long>(
            "northstar.cache.l1.hits",
            unit: "{hit}",
            description: "Requests served from L1 local in-memory cache.");

        _l2HitsCounter = _meter.CreateCounter<long>(
            "northstar.cache.l2.hits",
            unit: "{hit}",
            description: "Requests served from L2 Redis distributed cache and accepted by HybridCache.");

        _missesCounter = _meter.CreateCounter<long>(
            "northstar.cache.misses",
            unit: "{miss}",
            description: "Requests that missed cache and required origin execution.");

        _originExecutionsCounter = _meter.CreateCounter<long>(
            "northstar.cache.origin.executions",
            unit: "{execution}",
            description: "Origin data-source factory executions.");

        _stampedeJoinsCounter = _meter.CreateCounter<long>(
            "northstar.cache.stampede.joins",
            unit: "{join}",
            description: "Concurrent requests that joined an existing in-flight HybridCache population.");

        _errorsCounter = _meter.CreateCounter<long>(
            "northstar.cache.errors",
            unit: "{error}",
            description: "Recoverable or unrecoverable cache operation errors.");

        _invalidationsCounter = _meter.CreateCounter<long>(
            "northstar.cache.invalidations",
            unit: "{invalidation}",
            description: "Cache key or tag invalidations executed.");

        _operationDurationMs = _meter.CreateHistogram<double>(
            "northstar.cache.operation.duration",
            unit: "ms",
            description: "End-to-end cache operation duration in milliseconds.");

        _originDurationMs = _meter.CreateHistogram<double>(
            "northstar.cache.origin.duration",
            unit: "ms",
            description: "Origin database fetch duration in milliseconds.");

        _meter.CreateObservableGauge(
            "northstar.cache.hit.ratio",
            ObserveHitRatio,
            unit: "1",
            description: "Ratio of confirmed cache hits (L1 + L2) to non-bypassed cache requests.");

        _meter.CreateObservableGauge(
            "northstar.cache.redis.available",
            () => _redisAvailability.IsAvailable ? 1 : 0,
            unit: "1",
            description: "1 when Redis distributed cache is configured and reachable; otherwise 0.");
    }

    public void RecordRequest(string module, string operation, string outcome, string source, double durationMs)
    {
        Interlocked.Increment(ref _totalRequests);

        var tags = new TagList
        {
            { "module", module },
            { "operation", operation },
            { "outcome", outcome },
            { "source", source }
        };

        _requestsCounter.Add(1, tags);
        _operationDurationMs.Record(durationMs, tags);

        switch (outcome)
        {
            case CacheOutcomes.L1Hit:
                Interlocked.Increment(ref _l1Hits);
                _l1HitsCounter.Add(1, new TagList { { "module", module }, { "operation", operation } });
                break;
            case CacheOutcomes.L2Hit:
                Interlocked.Increment(ref _l2Hits);
                _l2HitsCounter.Add(1, new TagList { { "module", module }, { "operation", operation } });
                break;
            case CacheOutcomes.CacheMiss:
                Interlocked.Increment(ref _misses);
                _missesCounter.Add(1, new TagList { { "module", module }, { "operation", operation } });
                break;
            case CacheOutcomes.StampedeJoin:
                Interlocked.Increment(ref _stampedeJoins);
                _stampedeJoinsCounter.Add(1, new TagList { { "module", module }, { "operation", operation } });
                break;
            case CacheOutcomes.CacheBypass:
                Interlocked.Increment(ref _bypasses);
                break;
            case CacheOutcomes.SourceUnknown:
                Interlocked.Increment(ref _sourceUnknowns);
                break;
        }
    }

    public void RecordOriginExecution(string module, string operation, double durationMs)
    {
        Interlocked.Increment(ref _originExecutions);
        var tags = new TagList
        {
            { "module", module },
            { "operation", operation }
        };
        _originExecutionsCounter.Add(1, tags);
        _originDurationMs.Record(durationMs, tags);
    }

    public void RecordError(string module, string operation, string errorKind)
    {
        Interlocked.Increment(ref _errors);
        _errorsCounter.Add(1, new TagList
        {
            { "module", module },
            { "operation", operation },
            { "error_kind", errorKind }
        });
    }

    public void RecordInvalidation(string module, string reason)
    {
        Interlocked.Increment(ref _invalidations);
        _invalidationsCounter.Add(1, new TagList
        {
            { "module", module },
            { "reason", reason }
        });
    }

    internal void RecordEventSourceLocalHit() => Interlocked.Increment(ref _esLocalHits);
    internal void RecordEventSourceLocalMiss() => Interlocked.Increment(ref _esLocalMisses);
    internal void RecordEventSourceDistributedHit() => Interlocked.Increment(ref _esDistributedHits);
    internal void RecordEventSourceDistributedMiss() => Interlocked.Increment(ref _esDistributedMisses);
    internal void RecordEventSourceDistributedFailure() => Interlocked.Increment(ref _esDistributedFailures);
    internal void RecordEventSourceStampedeJoin() => Interlocked.Increment(ref _esStampedeJoins);
    internal void RecordEventSourceTagInvalidation() => Interlocked.Increment(ref _esTagInvalidations);

    public CacheMetricsSnapshot GetSnapshot() => new(
        TotalRequests: Volatile.Read(ref _totalRequests),
        L1Hits: Volatile.Read(ref _l1Hits),
        L2Hits: Volatile.Read(ref _l2Hits),
        Misses: Volatile.Read(ref _misses),
        OriginExecutions: Volatile.Read(ref _originExecutions),
        StampedeJoins: Volatile.Read(ref _stampedeJoins),
        Bypasses: Volatile.Read(ref _bypasses),
        Errors: Volatile.Read(ref _errors),
        Invalidations: Volatile.Read(ref _invalidations),
        SourceUnknowns: Volatile.Read(ref _sourceUnknowns),
        HitRatio: ObserveHitRatio(),
        RedisAvailable: _redisAvailability.IsAvailable,
        EventSourceLocalHits: Volatile.Read(ref _esLocalHits),
        EventSourceLocalMisses: Volatile.Read(ref _esLocalMisses),
        EventSourceDistributedHits: Volatile.Read(ref _esDistributedHits),
        EventSourceDistributedMisses: Volatile.Read(ref _esDistributedMisses),
        EventSourceDistributedFailures: Volatile.Read(ref _esDistributedFailures),
        EventSourceStampedeJoins: Volatile.Read(ref _esStampedeJoins),
        EventSourceTagInvalidations: Volatile.Read(ref _esTagInvalidations));

    private double ObserveHitRatio()
    {
        var total = Volatile.Read(ref _totalRequests);
        var bypasses = Volatile.Read(ref _bypasses);
        var eligible = total - bypasses;
        if (eligible <= 0) return 0d;

        var hits = Volatile.Read(ref _l1Hits) + Volatile.Read(ref _l2Hits);
        return (double)hits / eligible;
    }

    public void Dispose() => _meter.Dispose();
}
