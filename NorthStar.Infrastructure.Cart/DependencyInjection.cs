using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Persistence.Cart;

namespace NorthStar.Infrastructure.Cart;

public static class DependencyInjection
{
    public static IServiceCollection AddCartInfrastructure(this IServiceCollection services, string connectionString) =>
        services.AddCartPersistence(connectionString, ConfigureSqlServer);

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
            .MigrationsHistoryTable("__CartMigrationsHistory", "dbo");
}
