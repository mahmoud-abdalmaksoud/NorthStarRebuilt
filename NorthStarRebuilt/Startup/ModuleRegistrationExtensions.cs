using NorthStar.Api.Admin;
using NorthStar.Api.Auth;
using NorthStar.Api.Cart;
using NorthStar.Api.Catalog;
using NorthStar.Api.Inventory;
using NorthStar.Api.Orders;
using NorthStar.Api.Payments;
using NorthStar.Api.Wishlist;
using NorthStar.Application.Admin;
using NorthStar.Application.Auth;
using NorthStar.Application.Cart;
using NorthStar.Application.Catalog;
using NorthStar.Application.Inventory;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.Abstractions;
using NorthStar.Application.Orders.EventHandlers;
using NorthStar.Application.Payments;
using NorthStar.Application.Wishlist;
using NorthStar.Infrastructure.Admin;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Cart;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Infrastructure.Orders;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Infrastructure.Payments;
using NorthStar.Infrastructure.Payments.Stripe;
using NorthStar.Infrastructure.Wishlist;

namespace NorthStarRebuilt.Startup;

internal static class ModuleRegistrationExtensions
{
    internal static IServiceCollection AddNorthStarModules(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var paymentsOptions = configuration.GetSection(PaymentsOptions.SectionName).Get<PaymentsOptions>()
            ?? new PaymentsOptions();

        AddModuleApplications(services, configuration, paymentsOptions);
        AddModuleInfrastructures(services, configuration, environment, paymentsOptions);

        return services;
    }

    internal static IMvcBuilder AddNorthStarModuleApis(this IMvcBuilder mvcBuilder)
    {
        ArgumentNullException.ThrowIfNull(mvcBuilder);

        return mvcBuilder
            .AddAdminApi()
            .AddCatalogApi()
            .AddAuthApi()
            .AddCartApi()
            .AddWishlistApi()
            .AddInventoryApi()
            .AddOrdersApi()
            .AddPaymentsApi();
    }

    private static void AddModuleApplications(
        IServiceCollection services,
        IConfiguration configuration,
        PaymentsOptions paymentsOptions)
    {
        services.AddCatalogApplication();
        services.AddAuthApplication();
        services.AddCartApplication();
        services.AddWishlistApplication(configuration.GetValue("Wishlist:MaxItems", WishlistOptions.DefaultMaxItems));
        services.AddInventoryApplication(configuration.GetSection(InventoryOptions.SectionName).Get<InventoryOptions>());
        services.AddOrdersApplication(configuration.GetSection(OrdersOptions.SectionName).Get<OrdersOptions>());
        services.AddPaymentsApplication(paymentsOptions);
        services.AddAdminApplication(configuration.GetSection(StoreReportingOptions.SectionName).Get<StoreReportingOptions>());
    }

    private static void AddModuleInfrastructures(
        IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        PaymentsOptions paymentsOptions)
    {
        // Validates ConnectionStrings:Catalog before downstream module DbContexts consume it.
        services.AddCatalogInfrastructure(configuration);
        var connectionString = configuration.GetConnectionString("Catalog")!;

        services.AddAdminInfrastructure(connectionString, configuration);
        services.AddAuthInfrastructure(connectionString, configuration);
        services.AddCartInfrastructure(connectionString);
        services.AddWishlistInfrastructure(connectionString);
        services.AddInventoryInfrastructure(connectionString);

        var stripeOptions = configuration.GetSection(StripeOptions.SectionName).Get<StripeOptions>();
        services.AddPaymentsInfrastructure(connectionString, stripeOptions);

        // Must be registered before AddOrdersInfrastructure, which falls back via TryAddSingleton to SimulatedPaymentGateway.
        if (paymentsOptions.IsStripeEnabled)
        {
            services.AddScoped<IPaymentGateway, PaymentsModuleOrderGatewayAdapter>();
        }

        services.AddOrdersInfrastructure(
            connectionString,
            configuration.GetSection(PaymentGatewayOptions.SectionName).Get<PaymentGatewayOptions>(),
            environment.IsDevelopment());
    }
}
