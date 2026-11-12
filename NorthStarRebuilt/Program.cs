using NorthStar.Api.Catalog;
using NorthStar.Api.Catalog.Http;
using NorthStar.Application.Catalog;
using NorthStar.Persistence.Catalog;
using NorthStarRebuilt.Http;
using Microsoft.EntityFrameworkCore;

namespace NorthStarRebuilt;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var connectionString = builder.Configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("ConnectionStrings:Catalog is required. Configure it with user secrets or ConnectionStrings__Catalog.");

        builder.Services.AddCatalogApplication();
        builder.Services.AddCatalogPersistence(connectionString);
        builder.Services.AddControllers().AddCatalogApi();
        builder.Services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => CatalogHttpErrors.Enrich(context.HttpContext, context.ProblemDetails));
        builder.Services.AddExceptionHandler<CatalogExceptionHandler>();
        builder.Services.AddOpenApi(options => options.AddOperationTransformer<CatalogOperationTransformer>());

        var app = builder.Build();
        if (args.Contains("--initialize-catalog", StringComparer.Ordinal))
        {
            if (!app.Environment.IsDevelopment())
                throw new InvalidOperationException("Catalog initialization is only available in Development.");
            using var scope = app.Services.CreateScope();
            var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            database.Database.EnsureCreated();
            Console.WriteLine("Catalog database initialized. No sample rows were inserted; run scripts/Seed-ClothingCatalog.ps1 through the API.");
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
        app.MapControllers();
        app.Run();
    }
}
