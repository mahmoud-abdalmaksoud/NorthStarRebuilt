using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Persistence.Catalog;

namespace NorthStarRebuilt.HealthChecks;

public sealed class DatabaseHealthCheckCache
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

public sealed class DatabaseHealthCheck(
    CatalogDbContext dbContext,
    ILogger<DatabaseHealthCheck> logger,
    DatabaseHealthCheckCache? cache = null) : IHealthCheck
{
    public const string HealthyDescription = "Database connection is available.";
    public const string UnhealthyDescription = "Database connection check failed.";
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (cache is not null && cache.TryGet(DateTime.UtcNow, out var cached))
            return cached;

        HealthCheckResult result;
        try
        {
            var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);
            if (canConnect)
            {
                result = HealthCheckResult.Healthy(HealthyDescription);
            }
            else
            {
                logger.LogWarning("Database connectivity health check failed because the database is unreachable.");
                result = HealthCheckResult.Unhealthy(UnhealthyDescription);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected error occurred during database connectivity health check.");
            result = HealthCheckResult.Unhealthy(UnhealthyDescription);
        }

        cache?.Set(result, DateTime.UtcNow.Add(CacheDuration));
        return result;
    }
}
