using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Infrastructure.Payments.Background;
using NorthStar.Infrastructure.Payments.Stripe;
using NorthStar.Persistence.Payments;

namespace NorthStar.Infrastructure.Payments;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsInfrastructure(
        this IServiceCollection services,
        string connectionString,
        StripeOptions? stripeOptions = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddPaymentsPersistence(connectionString, ConfigureSqlServer);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(new PaymentsOptions());

        var rawStripe = stripeOptions ?? new StripeOptions();
        var effectiveStripe = new StripeOptions
        {
            ApiKey = string.IsNullOrWhiteSpace(rawStripe.ApiKey) ? null : rawStripe.ApiKey.Trim(),
            WebhookSecret = string.IsNullOrWhiteSpace(rawStripe.WebhookSecret) ? null : rawStripe.WebhookSecret.Trim(),
            SuccessUrl = string.IsNullOrWhiteSpace(rawStripe.SuccessUrl)
                ? "https://localhost:5001/checkout/success?session_id={CHECKOUT_SESSION_ID}&order_id={ORDER_ID}"
                : rawStripe.SuccessUrl.Trim(),
            CancelUrl = string.IsNullOrWhiteSpace(rawStripe.CancelUrl)
                ? "https://localhost:5001/checkout/cancel?order_id={ORDER_ID}"
                : rawStripe.CancelUrl.Trim(),
            CheckoutSessionExpirationMinutes = Math.Clamp(
                rawStripe.CheckoutSessionExpirationMinutes > 0
                    ? rawStripe.CheckoutSessionExpirationMinutes
                    : StripeOptions.MinCheckoutSessionExpirationMinutes,
                StripeOptions.MinCheckoutSessionExpirationMinutes,
                StripeOptions.MaxCheckoutSessionExpirationMinutes),
            WebhookToleranceSeconds = rawStripe.WebhookToleranceSeconds > 0
                ? rawStripe.WebhookToleranceSeconds
                : 300,
            IntegrationIdentifier = string.IsNullOrWhiteSpace(rawStripe.IntegrationIdentifier)
                ? StripeOptions.DefaultIntegrationIdentifier
                : rawStripe.IntegrationIdentifier.Trim()
        };

        services.TryAddSingleton(effectiveStripe);
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.TryAddSingleton<IPaymentGateway>(sp => new StripePaymentGateway(
            sp.GetRequiredService<StripeOptions>(),
            sp.GetRequiredService<TimeProvider>(),
            stripeClient: null,
            sp.GetService<ILogger<StripePaymentGateway>>()));

        services.AddSingleton<PaymentsOutboxProcessor>();
        services.AddSingleton<IPaymentsOutboxTrigger>(sp => sp.GetRequiredService<PaymentsOutboxProcessor>());
        services.AddHostedService<PaymentsOutboxBackgroundService>();
        return services;
    }

    internal static void ConfigureSqlServer(SqlServerDbContextOptionsBuilder options) =>
        options.MigrationsAssembly(typeof(DependencyInjection).Assembly.GetName().Name)
            .MigrationsHistoryTable("__PaymentsMigrationsHistory", "dbo");
}
