using Microsoft.Extensions.Options;

namespace NorthStar.Infrastructure.Catalog.Search;

/// <summary>
/// Thread-safe circuit breaker protecting search latency from cascading failures when an external
/// embedding provider is unreachable, rate-limited, or timing out.
/// </summary>
internal sealed class EmbeddingCircuitBreaker(
    IOptions<SemanticSearchOptions> options,
    TimeProvider? timeProvider = null)
{
    private readonly Lock _gate = new();
    private readonly SemanticSearchOptions _options = options.Value;
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    private int _consecutiveFailures;
    private DateTimeOffset? _openedUntilUtc;

    public bool IsOpen
    {
        get
        {
            lock (_gate)
            {
                return _openedUntilUtc.HasValue && _timeProvider.GetUtcNow() < _openedUntilUtc.Value;
            }
        }
    }

    public bool TryEnter()
    {
        lock (_gate)
        {
            if (!_openedUntilUtc.HasValue)
                return true;

            if (_timeProvider.GetUtcNow() >= _openedUntilUtc.Value)
            {
                // Half-open probe: allow next request through; failure re-opens immediately.
                _openedUntilUtc = null;
                return true;
            }

            return false;
        }
    }

    public void RecordSuccess()
    {
        lock (_gate)
        {
            _consecutiveFailures = 0;
            _openedUntilUtc = null;
        }
    }

    public bool RecordFailure()
    {
        lock (_gate)
        {
            _consecutiveFailures++;
            if (_consecutiveFailures >= _options.CircuitBreakerFailureThreshold)
            {
                _openedUntilUtc = _timeProvider.GetUtcNow().AddSeconds(_options.CircuitBreakerOpenSeconds);
                return true;
            }

            return false;
        }
    }
}
