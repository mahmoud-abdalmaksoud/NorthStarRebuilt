using NorthStar.Api.Auth;
using NorthStar.Api.Cart;
using NorthStar.Api.Catalog;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory;
using NorthStar.Api.Orders;
using NorthStar.Api.Payments;
using NorthStar.Api.Wishlist;
using NorthStar.Application.Auth;
using NorthStar.Application.Cart;
using NorthStar.Application.Catalog;
using NorthStar.Application.Inventory;
using NorthStar.Application.Orders;
using NorthStar.Application.Orders.EventHandlers;
using NorthStar.Application.Payments;
using NorthStar.Application.Wishlist;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Cart;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Infrastructure.Orders;
using NorthStar.Infrastructure.Orders.Payments;
using NorthStar.Infrastructure.Payments;
using NorthStar.Infrastructure.Payments.Stripe;
using NorthStar.Infrastructure.Wishlist;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Payments;
using NorthStar.Persistence.Wishlist;
using NorthStarRebuilt.Authentication;
using NorthStarRebuilt.HealthChecks;
using NorthStarRebuilt.Http;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Persistence;
using NorthStarRebuilt.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Serilog;

namespace NorthStarRebuilt;

public class Program
{
    public static async Task Main(string[] args)
    {
        SerilogSetup.EnableSelfLog();
        if (Log.Logger.GetType().Name == "SilentLogger")
        {
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.Console()
                .CreateLogger();
        }

        try
        {
            const string InitializeCatalog = "--initialize-catalog";
            const string InitializeCart = "--initialize-cart";
            const string InitializeWishlist = "--initialize-wishlist";
            const string InitializeInventory = "--initialize-inventory";
            const string InitializeOrders = "--initialize-orders";
            const string InitializePayments = "--initialize-payments";
            const string InitializeLogging = "--initialize-logging";
            const string ProvisionRoles = "--provision-auth-roles";
            const string ProvisionAdmin = "--provision-auth-admin";
            var commands = args.Where(arg => arg is InitializeCatalog or InitializeCart or InitializeWishlist
                or InitializeInventory or InitializeOrders or InitializePayments or InitializeLogging or ProvisionRoles or ProvisionAdmin).ToArray();
            if (commands.Length > 1)
                throw new InvalidOperationException("Run one provisioning or initialization command at a time.");

            var command = commands.SingleOrDefault();
            var builder = WebApplication.CreateBuilder(command is null ? args : args.Where(arg => arg != command).ToArray());
            builder.WebHost.ConfigureKestrelSecurity(builder.Configuration);
            var connectionString = builder.Configuration.GetConnectionString("Catalog");

            builder.Services.AddApplicationLogging(builder.Configuration, builder.Environment, connectionString);
            builder.Services.AddCatalogApplication();
            builder.Services.AddAuthApplication();
            builder.Services.AddCartApplication();
            builder.Services.AddWishlistApplication(builder.Configuration.GetValue("Wishlist:MaxItems", WishlistOptions.DefaultMaxItems));
            var paymentsOptions = builder.Configuration.GetSection(PaymentsOptions.SectionName).Get<PaymentsOptions>() ?? new PaymentsOptions();
            builder.Services.AddInventoryApplication(builder.Configuration.GetSection(InventoryOptions.SectionName).Get<InventoryOptions>());
            builder.Services.AddOrdersApplication(builder.Configuration.GetSection(OrdersOptions.SectionName).Get<OrdersOptions>());
            builder.Services.AddPaymentsApplication(paymentsOptions);
            builder.Services.AddCatalogInfrastructure(builder.Configuration);
            connectionString = builder.Configuration.GetConnectionString("Catalog")!;
            builder.Services.AddAuthInfrastructure(connectionString, builder.Configuration);
            builder.Services.AddCartInfrastructure(connectionString);
            builder.Services.AddWishlistInfrastructure(connectionString);
            builder.Services.AddInventoryInfrastructure(connectionString);
            var stripeOptions = builder.Configuration.GetSection(StripeOptions.SectionName).Get<StripeOptions>();
            builder.Services.AddPaymentsInfrastructure(
                connectionString,
                stripeOptions);
            if (paymentsOptions.IsStripeEnabled)
            {
                builder.Services.AddScoped<NorthStar.Application.Orders.Abstractions.IPaymentGateway, PaymentsModuleOrderGatewayAdapter>();
            }
            builder.Services.AddOrdersInfrastructure(
                connectionString,
                builder.Configuration.GetSection(PaymentGatewayOptions.SectionName).Get<PaymentGatewayOptions>(),
                builder.Environment.IsDevelopment());
            builder.Services.AddApiHealthChecks();
            builder.Services.AddApiAuthentication(builder.Configuration);
            builder.Services.AddApiSecurity(builder.Configuration, builder.Environment);
            builder.Services.AddResponseCaching();
            var jsonMaxDepth = Math.Clamp(
                builder.Configuration.GetValue("Security:RequestLimits:JsonMaxDepth", 32),
                8,
                64);
            builder.Services.AddControllers()
                .AddJsonOptions(options => options.JsonSerializerOptions.MaxDepth = jsonMaxDepth)
                .AddCatalogApi().AddAuthApi().AddCartApi().AddWishlistApi().AddInventoryApi().AddOrdersApi().AddPaymentsApi()
                .ConfigureApiBehaviorOptions(options =>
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
            if (command == InitializePayments)
            {
                if (!app.Environment.IsDevelopment())
                    throw new InvalidOperationException("Payments initialization is only available in Development.");
                await using var scope = app.Services.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<PaymentsDbContext>();
                await database.Database.MigrateAsync();
                Console.WriteLine("Payments migrations applied.");
                return;
            }
            if (command == InitializeLogging)
            {
                if (!app.Environment.IsDevelopment())
                    throw new InvalidOperationException("Logging initialization is only available in Development.");
                await using var scope = app.Services.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<LoggingDbContext>();
                await database.Database.MigrateAsync();
                Console.WriteLine("Logging migrations applied.");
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

            var requestLogger = app.Services.GetRequiredService<Serilog.ILogger>();
            var httpsOptions = builder.Configuration.GetSection($"{SecurityOptions.SectionName}:Https").Get<HttpsSecurityOptions>()
                ?? new HttpsSecurityOptions();

            app.UseForwardedHeaders();
            app.UseMiddleware<CorrelationIdMiddleware>();
            app.UseSerilogRequestLogging(options =>
            {
                options.Logger = requestLogger;
                SerilogSetup.ConfigureRequestLogging(options);
            });
            app.UseMiddleware<SecurityHeadersMiddleware>();
            app.UseExceptionHandler(new ExceptionHandlerOptions
            {
                SuppressDiagnosticsCallback = _ => true
            });
            app.UseStatusCodePages(async context =>
            {
                var http = context.HttpContext;
                await http.Response.WriteAsJsonAsync(ApiHttpErrors.Create(http, http.Response.StatusCode),
                    options: null, contentType: "application/problem+json", cancellationToken: http.RequestAborted);
            });
            if (!app.Environment.IsDevelopment())
            {
                if (httpsOptions.EnableHsts)
                    app.UseHsts();
                if (httpsOptions.EnableHttpsRedirection)
                    app.UseHttpsRedirection();
            }
            if (app.Environment.IsDevelopment())
            {
                app.MapOpenApi().AllowAnonymous();
                app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "NorthStar API v1"));
            }

            app.UseRouting();
            app.UseCors(AuthPolicies.SpaClient);
            app.UseAuthentication();
            app.UseMiddleware<UserContextLoggingMiddleware>();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.UseRequestTimeouts();
            app.UseResponseCachingWithObservability();
            if (app.Environment.IsDevelopment())
            {
                app.MapGet("/", () => Results.Redirect("/swagger/index.html")).AllowAnonymous();
            }
            else
            {
                app.MapGet("/", () => "Hello World!").AllowAnonymous();
            }
            app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false })
                .AllowAnonymous()
                .RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);
            app.MapHealthChecks("/health/ready", new HealthCheckOptions
            {
                Predicate = registration => registration.Tags.Contains("ready")
            })
                .AllowAnonymous()
                .RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);
            app.MapApiHealthChecks();
            app.MapControllers();

            var startupLogger = app.Services.GetRequiredService<ILogger<Program>>();
            app.ValidateProductionSecurityStartup(builder.Configuration, paymentsOptions, stripeOptions, connectionString, startupLogger);
            startupLogger.LogInformation(
                "NorthStar API host initialized in {Environment} environment.",
                app.Environment.EnvironmentName);

            await app.RunAsync();
        }
        catch (Exception ex) when (ex is not HostAbortedException)
        {
            Log.Fatal(ex, "NorthStar API host terminated unexpectedly.");
            throw;
        }
        finally
        {
            await Log.CloseAndFlushAsync();
        }
    }

    private static string GetRequiredEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Set {name} to provision an administrator.");
}
