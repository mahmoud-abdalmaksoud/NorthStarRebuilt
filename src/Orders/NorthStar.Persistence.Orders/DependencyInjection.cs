using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Admin;
using NorthStar.Persistence.Orders.Application;

namespace NorthStar.Persistence.Orders;

public static class DependencyInjection
{
    public static IServiceCollection AddOrdersPersistence(this IServiceCollection services, string connectionString,
        Action<SqlServerDbContextOptionsBuilder>? configureSqlServer = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<OrdersDbContext>(options => options.UseSqlServer(connectionString, configureSqlServer));
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IOrderReadRepository, OrderReadRepository>();
        services.AddScoped<IOrdersUnitOfWork, OrdersUnitOfWork>();
        services.AddScoped<ICheckoutIdempotencyStore, CheckoutIdempotencyStore>();
        services.AddScoped<IProcessedPaymentEventStore, ProcessedPaymentEventStore>();
        services.AddScoped<AdminOrdersService>();
        services.AddScoped<IAdminOrdersService>(sp => sp.GetRequiredService<AdminOrdersService>());
        services.AddScoped<IOrdersReportingService>(sp => sp.GetRequiredService<AdminOrdersService>());
        return services;
    }
}
