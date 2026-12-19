using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Application.Catalog;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Persistence.Catalog;
using Xunit;

namespace NorthStar.Infrastructure.Catalog.Tests;

public sealed class InfrastructureTests
{
    internal const string UnreachableConnection =
        "Server=127.0.0.1,1;Database=CatalogInfrastructureTests;Integrated Security=True;Connect Timeout=1;ConnectRetryCount=0;TrustServerCertificate=True";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Server=localhost")]
    [InlineData("Database=Catalog")]
    [InlineData("Server=localhost;Database=Catalog;secret-password=do-not-log-this")]
    public void Configuration_fails_without_connecting_or_disclosing_values(string? connectionString)
    {
        var configuration = Configuration(connectionString);
        var error = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddCatalogInfrastructure(configuration));
        Assert.Contains("ConnectionStrings:Catalog", error.Message);
        Assert.DoesNotContain("do-not-log-this", error.ToString());
    }

    [Fact]
    public void Composition_registers_scoped_ports_and_the_migration_assembly_without_connecting()
    {
        using var provider = CreateProvider(UnreachableConnection);
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        var database = first.ServiceProvider.GetRequiredService<CatalogDbContext>();
        Assert.Same(database, first.ServiceProvider.GetRequiredService<CatalogDbContext>());
        Assert.NotSame(database, second.ServiceProvider.GetRequiredService<CatalogDbContext>());
        Assert.NotNull(first.ServiceProvider.GetRequiredService<IProductWriteRepository>());
        Assert.NotNull(first.ServiceProvider.GetRequiredService<IProductReadRepository>());
        Assert.NotNull(first.ServiceProvider.GetRequiredService<ICatalogUnitOfWork>());
        Assert.Equal(ConnectionState.Closed, database.Database.GetDbConnection().State);
        Assert.Equal(typeof(DependencyInjection).Assembly, database.GetService<IMigrationsAssembly>().Assembly);
        Assert.Collection(database.Database.GetMigrations(),
            migration => Assert.EndsWith("_InitialCatalog", migration, StringComparison.Ordinal),
            migration => Assert.EndsWith("_ExtendCategoryLifecycle", migration, StringComparison.Ordinal),
            migration => Assert.EndsWith("_OptimizeProductListingIndexes", migration, StringComparison.Ordinal),
            migration => Assert.EndsWith("_AddCatalogSearchOutbox", migration, StringComparison.Ordinal));
        Assert.False(database.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Migration_script_contains_the_catalog_constraints_and_history_without_physical_views()
    {
        using var provider = CreateProvider(UnreachableConnection);
        using var scope = provider.CreateScope();
        var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var script = database.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("[__EFMigrationsHistory]", script);
        Assert.Contains("CREATE TABLE [ProductVariantImages]", script);
        Assert.Contains("CK_Products_DiscountPrice", script);
        Assert.Contains("CK_ProductReviews_RatingValue", script);
        Assert.Contains("[RowVersion] rowversion NULL", script);
        Assert.Contains("CREATE UNIQUE INDEX [IX_ProductVariants_VariantSKU]", script);
        Assert.Contains("IF NOT EXISTS", script);
        Assert.DoesNotContain("CREATE VIEW", script, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Unreachable_database_is_unhealthy_but_an_empty_liveness_selection_is_healthy()
    {
        await using var provider = CreateProvider(UnreachableConnection);
        var health = provider.GetRequiredService<HealthCheckService>();
        var live = await health.CheckHealthAsync(_ => false);
        Assert.Equal(HealthStatus.Healthy, live.Status);
        var ready = await health.CheckHealthAsync(registration => registration.Tags.Contains("ready"));
        Assert.Equal(HealthStatus.Unhealthy, ready.Status);
        Assert.Single(ready.Entries);
    }

    internal static IConfiguration Configuration(string? connectionString) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = connectionString
        }).Build();

    internal static ServiceProvider CreateProvider(string connectionString)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddCatalogApplication();
        services.AddCatalogInfrastructure(Configuration(connectionString));
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
