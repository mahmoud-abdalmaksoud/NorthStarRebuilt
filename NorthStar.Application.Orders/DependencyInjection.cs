using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.Checkout;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.EventHandlers;
using NorthStar.Application.Payments.Abstractions;

namespace NorthStar.Application.Orders;

public static class DependencyInjection
{
    public static IServiceCollection AddOrdersApplication(this IServiceCollection services, OrdersOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolvedOptions = options ?? new OrdersOptions();
        if (!resolvedOptions.IsValid())
            throw new ArgumentException("Orders options contain invalid values.", nameof(options));

        services.AddSingleton(resolvedOptions);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<PlaceOrderCommand>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<PlaceOrderCommandValidator>();
        services.AddScoped<OrdersCommandExecutor>();
        services.AddScoped<CheckoutPricingService>();
        services.AddScoped<IOrderPaymentInfoProvider, OrderPaymentInfoProvider>();
        services.TryAddSingleton<IShippingCalculator, ConfiguredShippingCalculator>();
        services.TryAddSingleton<ITaxCalculator, ConfiguredTaxCalculator>();
        services.TryAddSingleton<ICouponEvaluator, ConfiguredCouponEvaluator>();
        return services;
    }
}
