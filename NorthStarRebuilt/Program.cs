using NorthStar.Api.Auth;
using NorthStar.Api.Cart;
using NorthStar.Api.Catalog;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory;
using NorthStar.Api.Orders;
using NorthStar.Api.Wishlist;
using NorthStar.Application.Auth;
using NorthStar.Application.Cart;
using NorthStar.Application.Catalog;
using NorthStar.Application.Inventory;
using NorthStar.Application.Orders;
using NorthStar.Application.Wishlist;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Cart;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Infrastructure.Orders;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Infrastructure.Wishlist;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Wishlist;
using NorthStarRebuilt.Authentication;
using NorthStarRebuilt.HealthChecks;
using NorthStarRebuilt.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace NorthStarRebuilt;

public class Program
{
    public static async Task Main(string[] args)
    {
        const string InitializeCatalog = "--initialize-catalog";
        const string InitializeCart = "--initialize-cart";
        const string InitializeWishlist = "--initialize-wishlist";
        const string InitializeInventory = "--initialize-inventory";
        const string InitializeOrders = "--initialize-orders";
        const string ProvisionRoles = "--provision-auth-roles";
        const string ProvisionAdmin = "--provision-auth-admin";
        var commands = args.Where(arg => arg is InitializeCatalog or InitializeCart or InitializeWishlist
            or InitializeInventory or InitializeOrders or ProvisionRoles or ProvisionAdmin).ToArray();
        if (commands.Length > 1)
            throw new InvalidOperationException("Run one provisioning or initialization command at a time.");

        var command = commands.SingleOrDefault();
        var builder = WebApplication.CreateBuilder(command is null ? args : args.Where(arg => arg != command).ToArray());
        builder.Services.AddCatalogApplication();
        builder.Services.AddAuthApplication();
        builder.Services.AddCartApplication();
        builder.Services.AddWishlistApplication(builder.Configuration.GetValue("Wishlist:MaxItems", WishlistOptions.DefaultMaxItems));
        builder.Services.AddInventoryApplication(builder.Configuration.GetSection(InventoryOptions.SectionName).Get<InventoryOptions>());
        builder.Services.AddOrdersApplication(builder.Configuration.GetSection(OrdersOptions.SectionName).Get<OrdersOptions>());
        builder.Services.AddCatalogInfrastructure(builder.Configuration);
        var connectionString = builder.Configuration.GetConnectionString("Catalog")!;
        builder.Services.AddAuthInfrastructure(connectionString, builder.Configuration);
        builder.Services.AddCartInfrastructure(connectionString);
        builder.Services.AddWishlistInfrastructure(connectionString);
        builder.Services.AddInventoryInfrastructure(connectionString);
        builder.Services.AddOrdersInfrastructure(
            connectionString,
            builder.Configuration.GetSection(PaymentGatewayOptions.SectionName).Get<PaymentGatewayOptions>(),
            builder.Environment.IsDevelopment());
        builder.Services.AddApiHealthChecks();
        builder.Services.AddApiAuthentication(builder.Configuration);
        builder.Services.AddControllers().AddCatalogApi().AddAuthApi().AddCartApi().AddWishlistApi().AddInventoryApi().AddOrdersApi().ConfigureApiBehaviorOptions(options =>
            options.InvalidModelStateResponseFactory = ApiHttpErrors.FromModelState);
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => ApiHttpErrors.Enrich(context.HttpContext, context.ProblemDetails));
        builder.Services.AddExceptionHandler<ApiExceptionHandler>();
        builder.Services.AddOpenApi("v1", options => options
            .AddDocumentTransformer<HealthCheckOpenApiDocumentTransformer>()
            .AddDocumentTransformer<BearerOpenApiTransformer>()
            .AddOperationTransformer<BearerOpenApiTransformer>()
            .AddOperationTransformer<CatalogOperationTransformer>());
        
        await using var app = builder.Build();
        if (command == InitializeCatalog)
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Catalog initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Catalog migrations applied. No sample rows were inserted; run scripts/Seed-ClothingCatalog.ps1 through the API.");
            return;
        }
        if (command == InitializeCart)
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Cart initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<CartDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Cart migrations applied.");
            return;
        }
        if (command == InitializeWishlist)
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Wishlist initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<WishlistDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Wishlist migrations applied.");
            return;
        }
        if (command == InitializeInventory)
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Inventory initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Inventory migrations applied.");
            return;
        }
        if (command == InitializeOrders)
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Orders initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<OrdersDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Orders migrations applied.");
            return;
        }
        if (command is ProvisionRoles or ProvisionAdmin)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
            var cancellationToken = app.Lifetime.ApplicationStopping;
            if (command == ProvisionRoles)
            {
                await provisioning.ProvisionRolesAsync(cancellationToken);
                Console.WriteLine("Auth roles provisioned.");
            }
            else
            {
                var email = GetRequiredEnvironmentVariable("NORTHSTAR_AUTH_ADMIN_EMAIL");
                var password = GetRequiredEnvironmentVariable("NORTHSTAR_AUTH_ADMIN_PASSWORD");
                await provisioning.ProvisionAdminAsync(email, password, cancellationToken);
                Console.WriteLine("Auth administrator created.");
            }
            return;
        }

        app.UseExceptionHandler();
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            await http.Response.WriteAsJsonAsync(ApiHttpErrors.Create(http, http.Response.StatusCode),
                options: null, contentType: "application/problem+json", cancellationToken: http.RequestAborted);
        });
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "NorthStar API v1"));
        }

        app.UseRouting();
        app.UseCors();
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.MapGet("/", () => Results.Redirect("/swagger/index.html"));
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        });
        app.MapApiHealthChecks();
        app.MapControllers();
        await app.RunAsync();
    }

    private static string GetRequiredEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Set {name} to provision an administrator.");
}
