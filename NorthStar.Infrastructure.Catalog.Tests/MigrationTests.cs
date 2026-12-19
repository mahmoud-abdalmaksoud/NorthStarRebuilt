using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;

namespace NorthStar.Infrastructure.Catalog.Tests;

public sealed class MigrationTests(ReusableSqlDatabaseFixture dbFixture) : IClassFixture<ReusableSqlDatabaseFixture>
{
    [SqlServerFact]
    public async Task Fresh_database_migrates_round_trips_an_aggregate_and_repeated_migration_preserves_data()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var provider = InfrastructureTests.CreateProvider(fixture.ConnectionString);
        var health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);

        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        await database.Database.MigrateAsync();
        Assert.Equal(database.Database.GetMigrations(), await database.Database.GetAppliedMigrationsAsync());
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);

        var product = CatalogTestData.CreateAggregate();
        database.Products.Add(product);
        await database.SaveChangesAsync();
        var version = database.Entry(product).Property<byte[]>("RowVersion").CurrentValue!.ToArray();
        database.ChangeTracker.Clear();
        await database.Database.MigrateAsync();

        var loaded = await CatalogTestData.LoadAggregateAsync(database, product.Id);
        Assert.Equal(2, loaded.Variants.Count);
        Assert.Equal(2, loaded.Images.Count);
        Assert.Equal(2, loaded.Reviews.Count);
        Assert.All(loaded.Variants, variant => Assert.Single(variant.VariantImages));
        Assert.NotNull(loaded.Brand);
        Assert.NotNull(loaded.Category!.ParentCategory);
        Assert.Equal(version, database.Entry(loaded).Property<byte[]>("RowVersion").CurrentValue);
    }

    [SqlServerFact]
    public async Task EnsureCreated_database_requires_explicit_baselining_and_retains_its_data()
    {
        var fixture = await dbFixture.GetCleanCatalogDatabaseAsync();
        await using var provider = InfrastructureTests.CreateProvider(fixture.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var product = CatalogTestData.CreateProduct();
        database.Products.Add(product);
        await database.SaveChangesAsync();

        var health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);
        await Assert.ThrowsAsync<SqlException>(() => database.Database.MigrateAsync());
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
        Assert.Equal(1, await database.Products.CountAsync());

        // This fixture has just created the exact current model. Only after that verification,
        // exercise the manual history-only adoption procedure documented for operators.
        var history = database.GetService<IHistoryRepository>();
        await database.Database.ExecuteSqlRawAsync(history.GetCreateIfNotExistsScript());
        foreach (var migration in database.Database.GetMigrations())
        {
            var baseline = new HistoryRow(migration, "10.0.14");
            await database.Database.ExecuteSqlRawAsync(history.GetInsertScript(baseline));
        }
        await database.Database.MigrateAsync();
        database.ChangeTracker.Clear();
        Assert.Equal(product.Id, (await database.Products.SingleAsync()).Id);
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);
    }

    [SqlServerFact]
    public async Task Readiness_rejects_unknown_history_and_initial_migration_can_be_rolled_back()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var provider = InfrastructureTests.CreateProvider(fixture.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        await database.Database.MigrateAsync();
        var history = database.GetService<IHistoryRepository>();
        var unexpected = new HistoryRow("99991231000000_UnexpectedMigration", "10.0.14");
        await database.Database.ExecuteSqlRawAsync(history.GetInsertScript(unexpected));
        var health = provider.GetRequiredService<HealthCheckService>();
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);
        await database.Database.ExecuteSqlRawAsync(history.GetDeleteScript(unexpected.MigrationId));
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);

        await database.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await database.Database.GetAppliedMigrationsAsync());
        Assert.Equal(HealthStatus.Unhealthy, (await health.CheckHealthAsync()).Status);
        await database.Database.MigrateAsync();
        Assert.Equal(0, await database.Products.CountAsync());
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync()).Status);
    }
}
