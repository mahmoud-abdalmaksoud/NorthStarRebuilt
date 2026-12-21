using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Infrastructure.Orders.Background;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Persistence.Orders;

namespace NorthStar.Infrastructure.Orders;

public static class DependencyInjection
{
    public static IServiceCollection AddOrdersInfrastructure(
        this IServiceCollection services,
        string connectionString,
        PaymentGatewayOptions? paymentOptions = null,
        bool isDevelopment = false)
    {
        services.AddOrdersPersistence(connectionString, ConfigureSqlServer);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new OrdersOptions());

        var rawPaymentOptions = paymentOptions ?? new PaymentGatewayOptions();
        var effectivePaymentOptions = new PaymentGatewayOptions
        {
            WebhookSecret = !string.IsNullOrWhiteSpace(rawPaymentOptions.WebhookSecret)
                ? rawPaymentOptions.WebhookSecret
                : (isDevelopment ? PaymentGatewayOptions.DefaultDevWebhookSecret : null),
            WebhookToleranceSeconds = rawPaymentOptions.WebhookToleranceSeconds > 0
                ? rawPaymentOptions.WebhookToleranceSeconds
                : 300
        };

        services.TryAddSingleton(effectivePaymentOptions);
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.TryAddSingleton<IPaymentGateway, SimulatedPaymentGateway>();
        services.AddSingleton<OrdersOutboxProcessor>();
        services.AddHostedService<OrdersOutboxBackgroundService>();
        services.AddHostedService<CheckoutIdempotencyCleanupService>();
        return services;
    }

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
            .MigrationsHistoryTable("__OrdersMigrationsHistory", "dbo")
            .CommandTimeout(30);
}
