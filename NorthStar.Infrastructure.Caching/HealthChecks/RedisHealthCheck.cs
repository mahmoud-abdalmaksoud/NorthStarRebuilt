using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Infrastructure.Caching.Configuration;
using NorthStar.Infrastructure.Caching.Diagnostics;
using NorthStar.Infrastructure.Caching.Redis;

namespace NorthStar.Infrastructure.Caching.HealthChecks;

public sealed class RedisHealthCheckCache
{
    private readonly Lock _lock = new();
    private DateTime _cachedUntilUtc = DateTime.MinValue;
    private HealthCheckResult? _cachedResult;

    public bool TryGet(DateTime utcNow, out HealthCheckResult result)
    {
        lock (_lock)
        {
            if (_cachedResult.HasValue && utcNow < _cachedUntilUtc)
            {
                result = _cachedResult.Value;
                return true;
            }
        }

        result = default;
        return false;
    }

    public void Set(HealthCheckResult result, DateTime expiresAtUtc)
    {
        lock (_lock)
        {
            _cachedResult = result;
            _cachedUntilUtc = expiresAtUtc;
        }
    }
}

/// <summary>
/// Reports Redis distributed cache availability without ever marking the API unhealthy when caching is optional.
/// Never discloses connection strings, credentials, or host endpoints in health response descriptions.
/// </summary>
public sealed class RedisHealthCheck(
    IOptionsMonitor<CachingOptions> optionsMonitor,
    IRedisAvailabilityTracker availabilityTracker,
    ILogger<RedisHealthCheck> logger,
    RedisHealthCheckCache? cache = null,
    IServiceProvider? serviceProvider = null) : IHealthCheck
{
    public const string HealthyDescription = "Redis distributed cache is available.";
    public const string DisabledDescription = "Redis distributed cache is not configured; local memory caching is active.";
    public const string DegradedDescription = "Redis distributed cache is unavailable; operating with local cache and database fallback.";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var options = optionsMonitor.CurrentValue;
        var provider = serviceProvider?.GetService(typeof(IRedisConnectionProvider)) as IRedisConnectionProvider;

        if (!options.Enabled || !options.Redis.Enabled || provider is null || !provider.IsConfigured)
        {
            return HealthCheckResult.Healthy(DisabledDescription);
        }

        if (cache is not null && cache.TryGet(DateTime.UtcNow, out var cached))
        {
            return cached;
        }

        HealthCheckResult result;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(options.Redis.HealthCheckTimeoutMilliseconds));

            var multiplexer = await provider.GetMultiplexerAsync(timeoutCts.Token);
            if (!multiplexer.IsConnected)
            {
                availabilityTracker.MarkUnavailable();
                logger.LogWarning("Redis health check reported degraded status because the connection is not established.");
                result = HealthCheckResult.Degraded(DegradedDescription);
            }
            else
            {
                var pingTask = multiplexer.GetDatabase().PingAsync();
                await pingTask.WaitAsync(timeoutCts.Token);
                availabilityTracker.MarkAvailable();
                result = HealthCheckResult.Healthy(HealthyDescription);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            availabilityTracker.MarkUnavailable();
            logger.LogWarning(ex, "Redis health check failed; API remains operational using database fallback.");
            result = HealthCheckResult.Degraded(DegradedDescription);
        }

        cache?.Set(result, DateTime.UtcNow.Add(CacheDuration));
        return result;
    }
}
