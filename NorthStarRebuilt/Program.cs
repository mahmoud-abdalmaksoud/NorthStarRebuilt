using NorthStar.Api.Catalog;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog;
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
        var builder = WebApplication.CreateBuilder(args);
        builder.Services.AddCatalogApplication();
        builder.Services.AddCatalogInfrastructure(builder.Configuration);
        builder.Services.AddControllers().AddCatalogApi();
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => CatalogHttpErrors.Enrich(context.HttpContext, context.ProblemDetails));
        builder.Services.AddExceptionHandler<CatalogExceptionHandler>();
        builder.Services.AddOpenApi(options => options.AddOperationTransformer<CatalogOperationTransformer>());

        await using var app = builder.Build();
        if (args.Contains("--initialize-catalog", StringComparer.Ordinal))
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Catalog initialization is only available in Development.");
            await using var scope = app.Services.CreateAsyncScope();
            var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            await database.Database.MigrateAsync();
            Console.WriteLine("Catalog migrations applied. No sample rows were inserted; run scripts/Seed-ClothingCatalog.ps1 through the API.");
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
}
