using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using NorthStar.Persistence.Cart;

namespace NorthStar.Infrastructure.Cart;

public sealed class CartDbContextFactory : IDesignTimeDbContextFactory<CartDbContext>
{
    public CartDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Catalog to target a SQL Server database.");

        return new CartDbContext(new DbContextOptionsBuilder<CartDbContext>()
            .UseSqlServer(connectionString, DependencyInjection.ConfigureSqlServer).Options);
    }
}
