using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace NorthStarRebuilt.Logging.Persistence;

public sealed class LoggingDbContextFactory : IDesignTimeDbContextFactory<LoggingDbContext>
{
    public LoggingDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Catalog to target a SQL Server database.");

        var options = new DbContextOptionsBuilder<LoggingDbContext>()
            .UseSqlServer(connectionString, LoggingDbContext.ConfigureSqlServer)
            .Options;

        return new LoggingDbContext(options);
    }
}
