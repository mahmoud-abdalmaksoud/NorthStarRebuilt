using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using NorthStar.Persistence.Wishlist;

namespace NorthStar.Infrastructure.Wishlist;

public sealed class WishlistDbContextFactory : IDesignTimeDbContextFactory<WishlistDbContext>
{
    public WishlistDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Catalog to target a SQL Server database.");

        return new WishlistDbContext(new DbContextOptionsBuilder<WishlistDbContext>()
            .UseSqlServer(connectionString, DependencyInjection.ConfigureSqlServer).Options);
    }
}
