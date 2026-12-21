using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Auth;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

[Collection(AuthSqlCollection.Name)]
public sealed class IdentityFoundationTests(AuthUseCaseFixture shared)
{
    private const string Password = "A-long-test-password-123!";

    [Fact]
    public async Task Identity_uses_the_auth_schema_and_configured_account_policy()
    {
        await using var provider = CreateProvider("Server=unused;Database=AuthModelTests;Integrated Security=True");
        await using var scope = provider.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
        var userType = Assert.Single(database.Model.GetEntityTypes(), entity => entity.ClrType == typeof(IdentityUser));
        Assert.All(database.Model.GetEntityTypes(), entity => Assert.Equal("auth", entity.GetSchema()));
        Assert.Contains(userType.GetIndexes(), index => index.IsUnique &&
            index.Properties.Single().Name == nameof(IdentityUser.NormalizedEmail));
        Assert.False(database.Database.HasPendingModelChanges());
        Assert.Collection(database.Database.GetMigrations(),
            migration => Assert.EndsWith("_InitialAuth", migration, StringComparison.Ordinal),
            migration => Assert.EndsWith("_AddRefreshTokens", migration, StringComparison.Ordinal),
            migration => Assert.EndsWith("_AddStaffAndCustomerProfiles", migration, StringComparison.Ordinal));
        var deployment = database.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        Assert.Contains("[dbo].[__AuthMigrationsHistory]", deployment);
        Assert.DoesNotContain("[Products]", deployment);

        Assert.True(users.Options.User.RequireUniqueEmail);
        Assert.Equal(12, users.Options.Password.RequiredLength);
        Assert.True(users.Options.Lockout.AllowedForNewUsers);
        Assert.Equal(5, users.Options.Lockout.MaxFailedAccessAttempts);
        Assert.Equal(TimeSpan.FromMinutes(15), users.Options.Lockout.DefaultLockoutTimeSpan);
    }

    [SqlServerFact]
    public async Task Auth_migrates_over_existing_catalog_data_and_roles_can_be_provisioned_repeatedly()
    {
        var fixture = await shared.ResetToEmptySchemaAsync();
        await using var provider = CreateProvider(fixture.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        var auth = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        await catalog.Database.MigrateAsync();
        var product = CatalogTestData.CreateProduct();
        catalog.Products.Add(product);
        await catalog.SaveChangesAsync();

        // Deploy the actual idempotent migration SQL used to upgrade an existing database.
        var script = auth.GetService<IMigrator>().GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);
        await auth.Database.OpenConnectionAsync();
        try
        {
            foreach (var batch in Regex.Split(script, @"(?m)^GO\r?$").Where(batch => !string.IsNullOrWhiteSpace(batch)))
                await auth.Database.ExecuteSqlRawAsync(batch);
        }
        finally
        {
            await auth.Database.CloseConnectionAsync();
        }
        await auth.Database.MigrateAsync();
        Assert.Equal(auth.Database.GetMigrations(), await auth.Database.GetAppliedMigrationsAsync());
        Assert.Equal(catalog.Database.GetMigrations(), await catalog.Database.GetAppliedMigrationsAsync());
        catalog.ChangeTracker.Clear();
        Assert.Equal(product.Id, (await catalog.Products.SingleAsync()).Id);

        await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            await using var operation = provider.CreateAsyncScope();
            var roles = operation.ServiceProvider.GetRequiredService<AuthProvisioning>();
            await roles.ProvisionRolesAsync(CancellationToken.None);
        }));
        await Program.Main([
            "--ConnectionStrings:Catalog", fixture.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--provision-auth-roles"
        ]);

        var seededRoles = await auth.Roles.OrderBy(role => role.Name).Select(role => role.Name).ToArrayAsync();
        Assert.Collection(seededRoles,
            name => Assert.Equal(AuthRoles.Admin, name),
            name => Assert.Equal(AuthRoles.Customer, name));
        Assert.Empty(await auth.Users.ToListAsync());
    }

    [SqlServerFact]
    public async Task Operator_creation_enforces_password_rules_hashes_credentials_and_rejects_existing_accounts()
    {
        var fixture = await shared.ResetToEmptySchemaAsync();
        await using var provider = CreateProvider(fixture.ConnectionString);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var database = services.GetRequiredService<AuthDbContext>();
        var provisioning = services.GetRequiredService<AuthProvisioning>();
        var users = services.GetRequiredService<UserManager<IdentityUser>>();
        await database.Database.MigrateAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provisioning.ProvisionAdminAsync("admin@example.test", Password, CancellationToken.None));
        Assert.Empty(await database.Users.ToListAsync());
        await provisioning.ProvisionRolesAsync(CancellationToken.None);
        var rejected = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provisioning.ProvisionAdminAsync("admin@example.test", "weak-password", CancellationToken.None));
        Assert.Contains("PasswordRequiresDigit", rejected.Message);
        Assert.Empty(await database.Users.ToListAsync());

        var existing = new IdentityUser("existing-customer") { Email = "customer@example.test" };
        Assert.True((await users.CreateAsync(existing, Password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(existing, AuthRoles.Customer)).Succeeded);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provisioning.ProvisionAdminAsync("CUSTOMER@example.test", Password, CancellationToken.None));
        Assert.Equal([AuthRoles.Customer], await users.GetRolesAsync(existing));

        await provisioning.ProvisionAdminAsync("admin@example.test", Password, CancellationToken.None);
        database.ChangeTracker.Clear();
        var admin = await users.FindByEmailAsync("ADMIN@example.test");
        Assert.NotNull(admin);
        Assert.Equal([AuthRoles.Admin], await users.GetRolesAsync(admin));
        Assert.NotNull(admin.PasswordHash);
        Assert.NotEqual(Password, admin.PasswordHash);
        Assert.True(await users.CheckPasswordAsync(admin, Password));
        Assert.False(await users.CheckPasswordAsync(admin, "different-password"));
        Assert.False(string.IsNullOrWhiteSpace(await users.GetSecurityStampAsync(admin)));
        Assert.True(await users.GetLockoutEnabledAsync(admin));
        for (var attempt = 0; attempt < users.Options.Lockout.MaxFailedAccessAttempts; attempt++)
            Assert.True((await users.AccessFailedAsync(admin)).Succeeded);
        Assert.True(await users.IsLockedOutAsync(admin));
    }

    private static ServiceProvider CreateProvider(string connectionString)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = connectionString
        }).Build();

        return new ServiceCollection()
            .AddLogging()
            .AddCatalogInfrastructure(configuration)
            .AddAuthInfrastructure(connectionString, configuration)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }
}
