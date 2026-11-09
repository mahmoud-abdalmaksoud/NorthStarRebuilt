using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Persistence.Catalog.Application;
using NorthStar.Persistence.Catalog.ReadModel;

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
        services.AddDbContext<CatalogReadContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<IProductWriteRepository, ProductWriteRepository>();
        services.AddScoped<ICatalogUnitOfWork, CatalogUnitOfWork>();
        services.AddScoped<IProductReadService, ProductReadService>();
        return services;
    }
}
