using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Inventory;
using NorthStar.Infrastructure.Inventory.Background;
using NorthStar.Persistence.Inventory;

namespace NorthStar.Infrastructure.Inventory;

public static class DependencyInjection
{
    public static IServiceCollection AddInventoryInfrastructure(this IServiceCollection services, string connectionString)
    {
        services.AddInventoryPersistence(connectionString, ConfigureSqlServer);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new InventoryOptions());
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddSingleton<InventoryOutboxProcessor>();
        services.AddHostedService<ReservationExpirationBackgroundService>();
        services.AddHostedService<InventoryOutboxBackgroundService>();
        return services;
    }

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
            .MigrationsHistoryTable("__InventoryMigrationsHistory", "dbo");
}
