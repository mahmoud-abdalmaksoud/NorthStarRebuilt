using NorthStar.Api.Catalog;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Persistence.Catalog;
using NorthStarRebuilt.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;

namespace NorthStarRebuilt;

public class Program
{
    public static async Task Main(string[] args)
    {
        const string InitializeCatalog = "--initialize-catalog";
        const string ProvisionRoles = "--provision-auth-roles";
        const string ProvisionAdmin = "--provision-auth-admin";
        var commands = args.Where(arg => arg is InitializeCatalog or ProvisionRoles or ProvisionAdmin).ToArray();
        if (commands.Length > 1)
            throw new InvalidOperationException("Run one provisioning or initialization command at a time.");

        var command = commands.SingleOrDefault();
        var builder = WebApplication.CreateBuilder(command is null ? args : args.Where(arg => arg != command).ToArray());
        builder.Services.AddCatalogApplication();
        builder.Services.AddCatalogInfrastructure(builder.Configuration);
        builder.Services.AddAuthInfrastructure(builder.Configuration.GetConnectionString("Catalog"));
        builder.Services.AddControllers().AddCatalogApi();
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => CatalogHttpErrors.Enrich(context.HttpContext, context.ProblemDetails));
        builder.Services.AddExceptionHandler<CatalogExceptionHandler>();
        builder.Services.AddOpenApi(options => options.AddOperationTransformer<CatalogOperationTransformer>());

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
            await http.Response.WriteAsJsonAsync(CatalogHttpErrors.Create(http, http.Response.StatusCode),
                options: null, contentType: "application/problem+json", cancellationToken: http.RequestAborted);
        });
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "Catalog API v1"));
        }

        app.MapGet("/", () => "Hello World!");
        app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains("ready")
        });
        app.MapControllers();
        await app.RunAsync();
    }

    private static string GetRequiredEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Set {name} to provision an administrator.");
}
