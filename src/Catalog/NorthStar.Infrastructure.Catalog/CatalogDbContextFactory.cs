using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using NorthStar.Persistence.Catalog;

namespace NorthStar.Infrastructure.Catalog;

public sealed class CatalogDbContextFactory : IDesignTimeDbContextFactory<CatalogDbContext>
{
    public CatalogDbContext CreateDbContext(string[] args)
    {
        // Tooling is independent of the web host and its launch profiles. No implicit database target.
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = CatalogDatabaseConfiguration.GetConnectionString(configuration);
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(connectionString, CatalogDatabaseConfiguration.ConfigureSqlServer).Options;
        return new CatalogDbContext(options);
    }
}
