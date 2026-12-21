using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Persistence.Payments.Application;

namespace NorthStar.Persistence.Payments;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsPersistence(
        this IServiceCollection services,
        string connectionString,
        Action<SqlServerDbContextOptionsBuilder>? configureSqlServer = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<PaymentsDbContext>(options => options.UseSqlServer(connectionString, configureSqlServer));
        services.AddScoped<IPaymentRepository, PaymentRepository>();
        services.AddScoped<IPaymentReadRepository, PaymentReadRepository>();
        services.AddScoped<IPaymentsUnitOfWork, PaymentsUnitOfWork>();
        services.AddScoped<IProcessedWebhookEventStore, ProcessedWebhookEventStore>();
        services.AddScoped<PaymentLedgerAndReportingService>();
        services.AddScoped<IPaymentLedgerStore>(sp => sp.GetRequiredService<PaymentLedgerAndReportingService>());
        services.AddScoped<IPaymentsReportingService>(sp => sp.GetRequiredService<PaymentLedgerAndReportingService>());
        return services;
    }
}
