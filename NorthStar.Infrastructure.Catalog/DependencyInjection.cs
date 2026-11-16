using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Persistence.Catalog;

namespace NorthStar.Infrastructure.Catalog;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = CatalogDatabaseConfiguration.GetConnectionString(configuration);
        services.AddCatalogPersistence(connectionString, CatalogDatabaseConfiguration.ConfigureSqlServer);
        services.AddHealthChecks().AddCheck<CatalogDatabaseHealthCheck>(
            "catalog-database", failureStatus: HealthStatus.Unhealthy, tags: ["ready"],
            timeout: TimeSpan.FromSeconds(5));
        return services;
    }
}
