using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Persistence.Catalog;

namespace NorthStarRebuilt.HealthChecks;

public sealed class DatabaseHealthCheck(
    CatalogDbContext dbContext,
    ILogger<DatabaseHealthCheck> logger) : IHealthCheck
{
    public const string HealthyDescription = "Database connection is available.";
    public const string UnhealthyDescription = "Database connection check failed.";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await dbContext.Database.CanConnectAsync(cancellationToken);
            if (canConnect)
            {
                return HealthCheckResult.Healthy(HealthyDescription);
            }

            logger.LogWarning("Database connectivity health check failed because the database is unreachable.");
            return HealthCheckResult.Unhealthy(UnhealthyDescription);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Unexpected error occurred during database connectivity health check.");
            return HealthCheckResult.Unhealthy(UnhealthyDescription);
        }
    }
}
