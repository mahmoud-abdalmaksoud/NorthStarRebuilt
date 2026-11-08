using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace NorthStar.Persistence.Catalog;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogPersistence(this IServiceCollection services, string connectionString)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var settings = new SqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(settings.DataSource) || string.IsNullOrWhiteSpace(settings.InitialCatalog))
        {
            throw new ArgumentException("A SQL Server connection string must specify a server and database.", nameof(connectionString));
        }

        services.AddDbContext<CatalogDbContext>(options => options.UseSqlServer(connectionString));
        return services;
    }
}
