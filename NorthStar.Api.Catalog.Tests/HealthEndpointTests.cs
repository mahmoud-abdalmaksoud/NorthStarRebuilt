using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class HealthEndpointTests(ReusableSqlDatabaseFixture dbFixture) : IClassFixture<ReusableSqlDatabaseFixture>
{
    [Fact]
    public async Task Initialization_command_rejects_production_before_connecting()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--initialize-catalog"
        ]));
        Assert.Contains("only available in Development", error.Message);
    }

    [SqlServerFact]
    public async Task Development_initialization_command_applies_migrations_and_exits_without_seeding()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", fixture.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-catalog"
        ]);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = fixture.ConnectionString })
            .Build();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddCatalogInfrastructure(config)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync());
        Assert.Equal(0, await database.Products.CountAsync());
        Assert.Equal(0, await database.Brands.CountAsync());
        Assert.Equal(0, await database.Categories.CountAsync());
    }

    [Fact]
    public async Task Host_starts_without_sql_and_health_responses_expose_only_status()
    {
        const string unavailable = "Server=127.0.0.1,1;Database=HealthTests;User ID=test;Password=do-not-disclose;Connect Timeout=1;ConnectRetryCount=0;TrustServerCertificate=True";
        await using var factory = new CatalogApiFactory(unavailable);
        using var client = factory.CreateClient();
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("Healthy", await live.Content.ReadAsStringAsync());

        using var ready = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("text/plain", ready.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Unhealthy", await ready.Content.ReadAsStringAsync());
    }

    [SqlServerFact]
    public async Task Readiness_becomes_healthy_after_explicit_migration_without_restarting_host()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var factory = new CatalogApiFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        using var before = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, before.StatusCode);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
            await database.Database.MigrateAsync();
        }

        using var after = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        Assert.Equal("Healthy", await after.Content.ReadAsStringAsync());
    }
}
