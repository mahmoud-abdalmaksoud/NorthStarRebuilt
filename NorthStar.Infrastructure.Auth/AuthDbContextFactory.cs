using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace NorthStar.Infrastructure.Auth;

public sealed class AuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    public AuthDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Catalog to the SQL Server target for Auth migrations.");

        var options = new DbContextOptionsBuilder<AuthDbContext>();
        DependencyInjection.ConfigureDatabase(options, connectionString);
        return new AuthDbContext(options.Options);
    }
}
