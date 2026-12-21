using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Admin.Auditing;
using NorthStar.Infrastructure.Auth;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Payments;
using NorthStar.Persistence.Wishlist;
using NorthStarRebuilt.Logging.Persistence;

namespace NorthStarRebuilt.Startup;

internal sealed class HostCommand
{
    private const string InitializeAuth = "--initialize-auth";
    private const string InitializeAudit = "--initialize-audit";
    private const string InitializeCatalog = "--initialize-catalog";
    private const string InitializeCart = "--initialize-cart";
    private const string InitializeWishlist = "--initialize-wishlist";
    private const string InitializeInventory = "--initialize-inventory";
    private const string InitializeOrders = "--initialize-orders";
    private const string InitializePayments = "--initialize-payments";
    private const string InitializeLogging = "--initialize-logging";
    private const string ProvisionRoles = "--provision-auth-roles";
    private const string ProvisionAdmin = "--provision-auth-admin";
    private const string ProvisionStaffAdmin = "--provision-staff-admin";
    private const string ReindexProducts = "--reindex-products";

    private readonly string? _command;

    private HostCommand(string? command, string[] builderArgs)
    {
        _command = command;
        BuilderArgs = builderArgs;
    }

    internal string[] BuilderArgs { get; }

    internal static HostCommand Parse(string[] args)
    {
        var commands = args.Where(IsKnownCommand).ToArray();
        if (commands.Length > 1)
            throw new InvalidOperationException("Run one provisioning or initialization command at a time.");

        var command = commands.SingleOrDefault();
        var builderArgs = command is null
            ? args
            : args.Where(arg => arg != command).ToArray();

        return new HostCommand(command, builderArgs);
    }

    internal async Task<bool> TryExecuteAsync(WebApplication app)
    {
        if (_command is null)
            return false;

        switch (_command)
        {
            case InitializeAuth:
                await MigrateDevelopmentDatabaseAsync<AuthDbContext>(app, "Auth", "Auth migrations applied.");
                return true;
            case InitializeAudit:
                await MigrateDevelopmentDatabaseAsync<AuditDbContext>(app, "Audit", "Audit migrations applied.");
                return true;
            case InitializeCatalog:
                await MigrateDevelopmentDatabaseAsync<CatalogDbContext>(
                    app,
                    "Catalog",
                    "Catalog migrations applied. No sample rows were inserted; run scripts/Seed-ClothingCatalog.ps1 through the API.");
                return true;
            case InitializeCart:
                await MigrateDevelopmentDatabaseAsync<CartDbContext>(app, "Cart", "Cart migrations applied.");
                return true;
            case InitializeWishlist:
                await MigrateDevelopmentDatabaseAsync<WishlistDbContext>(app, "Wishlist", "Wishlist migrations applied.");
                return true;
            case InitializeInventory:
                await MigrateDevelopmentDatabaseAsync<InventoryDbContext>(app, "Inventory", "Inventory migrations applied.");
                return true;
            case InitializeOrders:
                await MigrateDevelopmentDatabaseAsync<OrdersDbContext>(app, "Orders", "Orders migrations applied.");
                return true;
            case InitializePayments:
                await MigrateDevelopmentDatabaseAsync<PaymentsDbContext>(app, "Payments", "Payments migrations applied.");
                return true;
            case InitializeLogging:
                await MigrateDevelopmentDatabaseAsync<LoggingDbContext>(app, "Logging", "Logging migrations applied.");
                return true;
            case ProvisionRoles:
            case ProvisionAdmin:
            case ProvisionStaffAdmin:
                await ProvisionAuthAsync(app, _command);
                return true;
            case ReindexProducts:
                await ReindexProductsAsync(app);
                return true;
            default:
                return false;
        }
    }

    private static bool IsKnownCommand(string arg) => arg is
        InitializeAuth or InitializeAudit or InitializeCatalog or
        InitializeCart or InitializeWishlist or InitializeInventory or
        InitializeOrders or InitializePayments or InitializeLogging or
        ProvisionRoles or ProvisionAdmin or ProvisionStaffAdmin or
        ReindexProducts;

    private static async Task ReindexProductsAsync(WebApplication app)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var indexer = scope.ServiceProvider.GetService<IProductSearchIndexer>()
            ?? throw new InvalidOperationException("Elasticsearch product search is disabled. Enable Elasticsearch:Enabled to reindex.");
        var result = await indexer.ReindexAllAsync(app.Lifetime.ApplicationStopping);
        Console.WriteLine(
            $"Elasticsearch reindex complete. Index={result.IndexName}, Alias={result.AliasName}, Indexed={result.IndexedCount}, Failed={result.FailedCount}, Embedded={result.EmbeddedCount}, EmbeddingFailed={result.EmbeddingFailedCount}, ElapsedMs={result.ElapsedMilliseconds}");
    }

    private static async Task MigrateDevelopmentDatabaseAsync<TDbContext>(
        WebApplication app,
        string moduleName,
        string completionMessage)
        where TDbContext : DbContext
    {
        if (!app.Environment.IsDevelopment())
            throw new InvalidOperationException($"{moduleName} initialization is only available in Development.");

        await using var scope = app.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<TDbContext>();
        await database.Database.MigrateAsync();
        Console.WriteLine(completionMessage);
    }

    private static async Task ProvisionAuthAsync(WebApplication app, string command)
    {
        await using var scope = app.Services.CreateAsyncScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
        var cancellationToken = app.Lifetime.ApplicationStopping;

        if (command == ProvisionRoles)
        {
            await provisioning.ProvisionRolesAsync(cancellationToken);
            Console.WriteLine("Auth roles provisioned.");
            return;
        }

        if (command == ProvisionAdmin)
        {
            var email = GetRequiredEnvironmentVariable("NORTHSTAR_AUTH_ADMIN_EMAIL");
            var password = GetRequiredEnvironmentVariable("NORTHSTAR_AUTH_ADMIN_PASSWORD");
            await provisioning.ProvisionAdminAsync(email, password, cancellationToken);
            Console.WriteLine("Auth administrator created.");
            return;
        }

        var staffEmail = GetRequiredEnvironmentVariable("NORTHSTAR_STAFF_ADMIN_EMAIL");
        var staffPassword = GetRequiredEnvironmentVariable("NORTHSTAR_STAFF_ADMIN_PASSWORD");
        var displayName = Environment.GetEnvironmentVariable("NORTHSTAR_STAFF_ADMIN_NAME");
        if (string.IsNullOrWhiteSpace(displayName))
            displayName = "Primary Administrator";
        var totpSecret = Environment.GetEnvironmentVariable("NORTHSTAR_STAFF_ADMIN_TOTP_SECRET");

        var result = await provisioning.ProvisionStaffAsync(
            staffEmail,
            staffPassword,
            displayName,
            [StaffRoles.SuperAdmin],
            totpSecret,
            cancellationToken);
        Console.WriteLine($"Staff SuperAdmin provisioned. StaffProfileId={result.StaffProfileId:D}");
    }

    private static string GetRequiredEnvironmentVariable(string name) =>
        Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Set {name} to provision an administrator.");
}
