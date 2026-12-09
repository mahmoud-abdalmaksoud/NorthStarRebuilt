using System.Diagnostics;
using System.Diagnostics.Tracing;

namespace NorthStar.Infrastructure.Caching.Diagnostics;

/// <summary>
/// Per-request observation state stored in <see cref="AsyncLocal{T}"/> while an application cache
/// call is executing. Populated strictly from verifiable synchronous signals (official HybridCache
/// EventSource callbacks on the same execution flow and direct origin factory execution).
/// Never uses elapsed timing or process-wide counter deltas.
/// </summary>
internal sealed class HybridCacheObservationContext
{
    private static readonly AsyncLocal<HybridCacheObservationContext?> CurrentScope = new();

    public static HybridCacheObservationContext? Current => CurrentScope.Value;

    public bool SawLocalCacheHit { get; private set; }
    public bool SawLocalCacheMiss { get; private set; }
    public bool SawDistributedCacheGet { get; private set; }
    public bool SawDistributedCacheHit { get; private set; }
    public bool SawDistributedCacheMiss { get; private set; }
    public bool SawDistributedCacheFailed { get; private set; }
    public bool SawStampedeJoin { get; private set; }
    public bool OriginFactoryExecuted { get; set; }
    public double OriginDurationMs { get; set; }
    public string? DistributedErrorKind { get; private set; }

    public static Scope Push(out HybridCacheObservationContext context)
    {
        var previous = CurrentScope.Value;
        context = new HybridCacheObservationContext();
        CurrentScope.Value = context;
        return new Scope(previous);
    }

    public void MarkLocalCacheHit() => SawLocalCacheHit = true;
    public void MarkLocalCacheMiss() => SawLocalCacheMiss = true;
    public void MarkDistributedCacheGet() => SawDistributedCacheGet = true;
    public void MarkDistributedCacheHit() => SawDistributedCacheHit = true;
    public void MarkDistributedCacheMiss() => SawDistributedCacheMiss = true;
    public void MarkDistributedCacheFailed(string? errorKind = null)
    {
        SawDistributedCacheFailed = true;
        if (!string.IsNullOrWhiteSpace(errorKind))
        {
            DistributedErrorKind = errorKind;
        }
    }

    public void MarkStampedeJoin() => SawStampedeJoin = true;

    public readonly struct Scope(HybridCacheObservationContext? previous) : IDisposable
    {
        public void Dispose() => CurrentScope.Value = previous;
    }
}

/// <summary>
/// Official <see cref="EventListener"/> subscribed to the <c>Microsoft.Extensions.Caching.Hybrid</c>
/// <see cref="EventSource"/> (supported public .NET tracing API, zero reflection against HybridCache internals).
/// Captures both aggregate EventSource counters and per-request signals when HybridCache emits events on the
/// active async execution context.
/// </summary>
internal sealed class HybridCacheEventSourceListener : EventListener
{
    public const string HybridCacheEventSourceName = "Microsoft-Extensions-HybridCache";

    private readonly CacheMetrics _metrics;
    private readonly int _listenerId;
    private static int _nextListenerId;

    // Track whether the listener is bound to the exact CacheMetrics instance via a static registry
    // so multiple DI containers in parallel tests do not leak EventSource callbacks into unrelated containers.
    private readonly Guid _instanceToken = Guid.NewGuid();

    public HybridCacheEventSourceListener(CacheMetrics metrics)
    {
        _metrics = metrics;
        _listenerId = Interlocked.Increment(ref _nextListenerId);

        // Enable immediately if the EventSource was already constructed before this listener subscribed.
        foreach (var source in EventSource.GetSources())
        {
            if (string.Equals(source.Name, HybridCacheEventSourceName, StringComparison.Ordinal))
            {
                EnableEvents(source, EventLevel.Verbose, EventKeywords.All);
            }
        }
    }

    public Guid InstanceToken => _instanceToken;

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        base.OnEventSourceCreated(eventSource);

        if (string.Equals(eventSource.Name, HybridCacheEventSourceName, StringComparison.Ordinal))
        {
            EnableEvents(eventSource, EventLevel.Verbose, EventKeywords.All);
        }
    }

    protected override void OnEventWritten(EventWrittenEventArgs eventData)
    {
        if (!string.Equals(eventData.EventSource.Name, HybridCacheEventSourceName, StringComparison.Ordinal))
        {
            return;
        }

        // Only attribute to this listener's CacheMetrics and active request context when the current
        // AsyncLocal scope belongs to this DI container (or when no ambient scope exists, update metrics
        // only for the active listener to avoid cross-container test interference).
        var active = ActiveCacheListenerScope.Current;
        if (active is not null && active.ListenerToken != _instanceToken)
        {
            return;
        }

        var context = HybridCacheObservationContext.Current;

        switch (eventData.EventName)
        {
            case "LocalCacheHit":
                _metrics.RecordEventSourceLocalHit();
                context?.MarkLocalCacheHit();
                break;

            case "LocalCacheMiss":
                _metrics.RecordEventSourceLocalMiss();
                context?.MarkLocalCacheMiss();
                break;

            case "DistributedCacheGet":
                context?.MarkDistributedCacheGet();
                break;

            case "DistributedCacheHit":
                _metrics.RecordEventSourceDistributedHit();
                context?.MarkDistributedCacheHit();
                break;

            case "DistributedCacheMiss":
                _metrics.RecordEventSourceDistributedMiss();
                context?.MarkDistributedCacheMiss();
                break;

            case "DistributedCacheFailed":
                _metrics.RecordEventSourceDistributedFailure();
                context?.MarkDistributedCacheFailed();
                break;

            case "StampedeJoin":
                _metrics.RecordEventSourceStampedeJoin();
                context?.MarkStampedeJoin();
                break;

            case "TagInvalidated":
                _metrics.RecordEventSourceTagInvalidation();
                break;
        }
    }

    internal sealed class ActiveCacheListenerScope
    {
        private static readonly AsyncLocal<ActiveCacheListenerScope?> CurrentHolder = new();
        public static ActiveCacheListenerScope? Current => CurrentHolder.Value;
        public Guid ListenerToken { get; }

        private ActiveCacheListenerScope(Guid listenerToken) => ListenerToken = listenerToken;

        public static Scope Push(Guid listenerToken)
        {
            var previous = CurrentHolder.Value;
            CurrentHolder.Value = new ActiveCacheListenerScope(listenerToken);
            return new Scope(previous);
        }

        public readonly struct Scope(ActiveCacheListenerScope? previous) : IDisposable
        {
            public void Dispose() => CurrentHolder.Value = previous;
        }
    }
}
