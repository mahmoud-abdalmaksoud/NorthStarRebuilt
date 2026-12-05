using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Payments.Commands;
using NorthStar.Application.Payments.Contracts;

namespace NorthStar.Application.Payments;

public static class DependencyInjection
{
    public static IServiceCollection AddPaymentsApplication(
        this IServiceCollection services,
        PaymentsOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);

        var resolvedOptions = options ?? new PaymentsOptions();
        if (!resolvedOptions.IsValid())
            throw new ArgumentException("Payments options contain invalid values.", nameof(options));

        services.AddSingleton(resolvedOptions);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<InitiateCheckoutPaymentForOrderCommand>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<InitiateCheckoutPaymentForOrderCommandValidator>();
        services.AddScoped<PaymentsCommandExecutor>();
        services.AddScoped<InitiateCheckoutPaymentCoordinator>();
        services.AddScoped<IPaymentsService, PaymentsService>();
        return services;
    }
}
