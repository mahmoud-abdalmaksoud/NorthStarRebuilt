using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Contracts;

namespace NorthStar.Application.Inventory;

public static class DependencyInjection
{
    public static IServiceCollection AddInventoryApplication(this IServiceCollection services, InventoryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var resolvedOptions = options ?? new InventoryOptions();
        if (!resolvedOptions.IsValid())
            throw new ArgumentException("Inventory options contain invalid values.", nameof(options));

        services.AddSingleton(resolvedOptions);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<ReceiveStockCommand>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<ReceiveStockCommandValidator>();
        services.AddScoped<InventoryCommandExecutor>();
        services.AddScoped<CatalogProductVerifier>();
        services.AddScoped<IInventoryAvailabilityService, InventoryAvailabilityService>();
        services.AddScoped<IInventoryReservationService, InventoryReservationService>();
        return services;
    }
}
