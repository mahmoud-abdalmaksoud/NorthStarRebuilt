using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Persistence.Wishlist;

namespace NorthStar.Infrastructure.Wishlist;

public static class DependencyInjection
{
    public static IServiceCollection AddWishlistInfrastructure(this IServiceCollection services, string connectionString) =>
        services.AddWishlistPersistence(connectionString, ConfigureSqlServer);

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
            .MigrationsHistoryTable("__WishlistMigrationsHistory", "dbo");
}
