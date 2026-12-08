using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NorthStar.Application.Common.Contracts;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Persistence.Inventory.Application;

namespace NorthStar.Persistence.Inventory;

public static class DependencyInjection
{
    public static IServiceCollection AddInventoryPersistence(this IServiceCollection services, string connectionString,
        Action<SqlServerDbContextOptionsBuilder>? configureSqlServer = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.TryAddSingleton(TimeProvider.System);
        services.AddDbContext<InventoryDbContext>(options => options.UseSqlServer(connectionString, configureSqlServer));
        services.AddScoped<IWarehouseRepository, WarehouseRepository>();
        services.AddScoped<IInventoryItemRepository, InventoryItemRepository>();
        services.AddScoped<IStockReservationRepository, StockReservationRepository>();
        services.AddScoped<IStockMovementRepository, StockMovementRepository>();
        services.AddScoped<IInventoryUnitOfWork, InventoryUnitOfWork>();
        services.AddScoped<IInventoryReadRepository, InventoryReadRepository>();
        services.AddScoped<InventoryReportingService>();
        services.AddScoped<IInventoryReportingService>(sp => sp.GetRequiredService<InventoryReportingService>());
        services.AddScoped<IInventoryReturnService>(sp => sp.GetRequiredService<InventoryReportingService>());
        services.AddScoped<IInventoryIdempotencyStore>(sp => sp.GetRequiredService<InventoryReportingService>());
        services.AddScoped<IAuthoritativeStockReader>(sp => sp.GetRequiredService<InventoryReportingService>());
        return services;
    }
}
