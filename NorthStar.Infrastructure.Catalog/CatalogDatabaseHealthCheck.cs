using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Persistence.Catalog;

namespace NorthStar.Infrastructure.Catalog;

internal sealed class CatalogDatabaseHealthCheck(CatalogDbContext database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await database.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                var expected = database.Database.GetMigrations().ToArray();
                var applied = (await database.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
                if (expected.Length == 0 || !expected.SequenceEqual(applied, StringComparer.Ordinal))
                    return HealthCheckResult.Unhealthy("Catalog migration history does not match this application.");

                return HealthCheckResult.Healthy("Catalog database migrations are up to date.");
            }
            finally
            {
                await database.Database.CloseConnectionAsync();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The health middleware logs failures; its default HTTP response exposes only status.
            return HealthCheckResult.Unhealthy("Catalog database readiness check failed.", exception);
        }
    }
}
