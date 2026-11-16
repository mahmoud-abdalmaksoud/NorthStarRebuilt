using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;

namespace NorthStar.Infrastructure.Catalog;

internal static class CatalogDatabaseConfiguration
{
    internal static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:Catalog is required. Configure it with user secrets or ConnectionStrings__Catalog.");

        SqlConnectionStringBuilder settings;
        try
        {
            settings = new SqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            // Parser errors can contain configuration values. Keep credentials out of diagnostics.
            throw new InvalidOperationException("ConnectionStrings:Catalog must be a valid SQL Server connection string.");
        }

        if (string.IsNullOrWhiteSpace(settings.DataSource) || string.IsNullOrWhiteSpace(settings.InitialCatalog))
            throw new InvalidOperationException("ConnectionStrings:Catalog must specify a SQL Server server and database.");

        return connectionString;
    }

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(CatalogDatabaseConfiguration).Assembly.GetName().Name);
}
