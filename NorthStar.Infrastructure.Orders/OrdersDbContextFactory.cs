using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;
using NorthStar.Persistence.Orders;

namespace NorthStar.Infrastructure.Orders;

public sealed class OrdersDbContextFactory : IDesignTimeDbContextFactory<OrdersDbContext>
{
    public OrdersDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var connectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Set ConnectionStrings__Catalog to target a SQL Server database.");

        return new OrdersDbContext(new DbContextOptionsBuilder<OrdersDbContext>()
            .UseSqlServer(connectionString, DependencyInjection.ConfigureSqlServer).Options);
    }
}
