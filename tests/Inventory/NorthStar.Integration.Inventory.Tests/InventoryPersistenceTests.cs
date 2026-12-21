using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Inventory;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using Xunit;

namespace NorthStar.Integration.Inventory.Tests;

[CollectionDefinition(Name)]
public sealed class InventoryPersistenceCollection : ICollectionFixture<InventoryPersistenceFixture>
{
    public const string Name = "InventoryPersistence";
}

public sealed class InventoryPersistenceFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private ServiceProvider? _services;
    private bool _schemaReady;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal ServiceProvider Services =>
        _services ?? throw new InvalidOperationException("Inventory service provider is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        _services = new ServiceCollection()
            .AddLogging()
            .AddInventoryApplication()
            .AddInventoryInfrastructure(_database.ConnectionString)
            .AddCatalogPersistence(_database.ConnectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await EnsureSchemaReadyAsync();
    }

    private async Task EnsureSchemaReadyAsync()
    {
        if (_schemaReady)
            return;

        await Database.ResetSchemaAsync();
        await using (var catalog = Database.CreateContext())
            await catalog.Database.EnsureCreatedAsync();

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        _schemaReady = true;
    }

    internal async Task<(SqlServerTestDatabase Database, ServiceProvider Services)> ResetToCatalogOnlyAsync()
    {
        await Database.ResetSchemaAsync();
        await using (var catalog = Database.CreateContext())
            await catalog.Database.EnsureCreatedAsync();
        _schemaReady = false;
        return (Database, Services);
    }

    internal async Task<(SqlServerTestDatabase Database, ServiceProvider Services)> ResetAsync()
    {
        await EnsureSchemaReadyAsync();
        await Database.ResetDataAsync();
        return (Database, Services);
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
            await _services.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

[Collection(InventoryPersistenceCollection.Name)]
public sealed class InventoryPersistenceTests(InventoryPersistenceFixture shared)
{
    [SqlServerFact]
    public async Task Migration_is_repeatable_and_reversible_in_the_shared_database()
    {
        var (database, services) = await shared.ResetToCatalogOnlyAsync();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

        await context.Database.MigrateAsync();
        await context.Database.MigrateAsync();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());

        await context.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await context.Database.GetAppliedMigrationsAsync());

        // Catalog tables remain untouched in the shared database.
        await using var catalog = database.CreateContext();
        Assert.Empty(await catalog.Products.ToListAsync());

        await context.Database.MigrateAsync();
        Assert.Empty(await context.Warehouses.ToListAsync());
    }

    [SqlServerFact]
    public async Task Constraints_unique_indexes_and_movement_immutability_are_enforced()
    {
        var (database, services) = await shared.ResetAsync();
        var (productId, variantId) = await SeedCatalogProductWithVariantAsync(database);

        Guid warehouseId;
        Guid itemId;
        await using (var scope = services.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            warehouseId = (await sender.Send(new CreateWarehouseCommand("WH-MAIN", "Main Hub", "10 Nile St", "Cairo", "Egypt"))).Value.Id;
            var received = await sender.Send(new ReceiveStockCommand(productId, variantId, warehouseId, 10, "PO-1", "admin-1"));
            Assert.True(received.IsSuccess);
            itemId = received.Value.InventoryItemId;
        }

        await using (var scope = services.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();

            // Duplicate variant (ProductId, ProductVariantId, WarehouseId) violates filtered unique index (2601).
            var dupVariant = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT inventory.InventoryItems (Id, ProductId, ProductVariantId, WarehouseId, OnHandQuantity, ReservedQuantity, CreatedAt)
                VALUES ({Guid.NewGuid()}, {productId}, {variantId}, {warehouseId}, 1, 0, SYSUTCDATETIME());
                """));
            Assert.Equal(2601, dupVariant.Number);

            // Standalone product (ProductVariantId IS NULL) also enforces unique (ProductId, WarehouseId).
            var standaloneProductId = Guid.NewGuid();
            await context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT inventory.InventoryItems (Id, ProductId, ProductVariantId, WarehouseId, OnHandQuantity, ReservedQuantity, CreatedAt)
                VALUES ({Guid.NewGuid()}, {standaloneProductId}, NULL, {warehouseId}, 5, 0, SYSUTCDATETIME());
                """);
            var dupStandalone = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT inventory.InventoryItems (Id, ProductId, ProductVariantId, WarehouseId, OnHandQuantity, ReservedQuantity, CreatedAt)
                VALUES ({Guid.NewGuid()}, {standaloneProductId}, NULL, {warehouseId}, 2, 0, SYSUTCDATETIME());
                """));
            Assert.Equal(2601, dupStandalone.Number);

            // CHECK constraint forbids ReservedQuantity > OnHandQuantity (SQL 547).
            var negativeAvailable = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE inventory.InventoryItems SET ReservedQuantity = 11 WHERE Id = {itemId};"));
            Assert.Equal(547, negativeAvailable.Number);

            // Historical StockMovements are strictly immutable in InventoryDbContext.
            var movement = await context.StockMovements.FirstAsync();
            context.StockMovements.Remove(movement);
            await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        }
    }

    [SqlServerFact]
    public async Task Concurrent_reservations_for_5_available_units_never_oversell()
    {
        var (database, services) = await shared.ResetAsync();
        var (productId, variantId) = await SeedCatalogProductWithVariantAsync(database);

        Guid warehouseId;
        await using (var setupScope = services.CreateAsyncScope())
        {
            var sender = setupScope.ServiceProvider.GetRequiredService<ISender>();
            warehouseId = (await sender.Send(new CreateWarehouseCommand("WH-RACE", "Race Hub", "10 St", "Cairo", "Egypt"))).Value.Id;
            var received = await sender.Send(new ReceiveStockCommand(productId, variantId, warehouseId, 5, "Initial stock", "admin-1", LowStockThreshold: 2));
            Assert.True(received.IsSuccess);
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<Result<ReservationDto>> TryReserveAsync(Guid orderId)
        {
            await using var scope = services.CreateAsyncScope();
            var sender = scope.ServiceProvider.GetRequiredService<ISender>();
            await gate.Task;
            return await sender.Send(new ReserveStockCommand(
                orderId,
                [new ReserveStockLineCommand(productId, variantId, 4, warehouseId)],
                "customer-checkout"));
        }

        var task1 = TryReserveAsync(Guid.NewGuid());
        var task2 = TryReserveAsync(Guid.NewGuid());
        gate.SetResult();

        var results = await Task.WhenAll(task1, task2);

        // Exactly ONE customer gets 4 units; the other MUST fail with InsufficientStock (or ConcurrentModification).
        Assert.Equal(1, results.Count(r => r.IsSuccess));
        var failure = Assert.Single(results, r => !r.IsSuccess);
        Assert.Contains(failure.Errors[0].Code, new[] { "inventory.insufficient_stock", "inventory.concurrent_modification" });

        // Verify exact database consistency: OnHand=5, Reserved=4, Available=1, 1 reservation, 2 movements, outbox staged.
        await using var verifyScope = services.CreateAsyncScope();
        var context = verifyScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var item = await context.InventoryItems.AsNoTracking().SingleAsync();
        Assert.Equal(5, item.OnHandQuantity);
        Assert.Equal(4, item.ReservedQuantity);
        Assert.Equal(1, item.AvailableQuantity);
        Assert.Equal(1, await context.StockReservations.CountAsync());
        Assert.Equal(2, await context.StockMovements.CountAsync());
        Assert.True(await context.OutboxMessages.AnyAsync(m => m.EventType == nameof(StockReservedIntegrationEvent)));
        Assert.True(await context.OutboxMessages.AnyAsync(m => m.EventType == nameof(LowStockThresholdReachedIntegrationEvent)));
    }

    [SqlServerFact]
    public async Task Concurrent_fulfill_and_release_on_same_reservation_allows_only_one()
    {
        var (database, services) = await shared.ResetAsync();
        var (productId, variantId) = await SeedCatalogProductWithVariantAsync(database);

        Guid warehouseId;
        Guid reservationId;
        await using (var setupScope = services.CreateAsyncScope())
        {
            var sender = setupScope.ServiceProvider.GetRequiredService<ISender>();
            warehouseId = (await sender.Send(new CreateWarehouseCommand("WH-STATE", "State Hub", "10 St", "Cairo", "Egypt"))).Value.Id;
            await sender.Send(new ReceiveStockCommand(productId, variantId, warehouseId, 10, "Initial", "admin-1"));
            var res = await sender.Send(new ReserveStockCommand(
                Guid.NewGuid(), [new ReserveStockLineCommand(productId, variantId, 3, warehouseId)], "order-svc"));
            Assert.True(res.IsSuccess);
            reservationId = res.Value.Id;
        }

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fulfillTask = Task.Run(async () =>
        {
            await using var scope = services.CreateAsyncScope();
            await gate.Task;
            return await scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new FulfillReservationCommand(reservationId, "payment-svc"));
        });

        var releaseTask = Task.Run(async () =>
        {
            await using var scope = services.CreateAsyncScope();
            await gate.Task;
            return await scope.ServiceProvider.GetRequiredService<ISender>()
                .Send(new ReleaseReservationCommand(reservationId, "Order cancelled", "order-svc"));
        });

        gate.SetResult();
        var results = await Task.WhenAll(fulfillTask, releaseTask);

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal(1, results.Count(r => !r.IsSuccess));

        await using var verifyScope = services.CreateAsyncScope();
        var context = verifyScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var item = await context.InventoryItems.AsNoTracking().SingleAsync();
        var reservation = await context.StockReservations.AsNoTracking().SingleAsync();

        if (reservation.Status == ReservationStatus.Fulfilled)
        {
            Assert.Equal(7, item.OnHandQuantity);
            Assert.Equal(0, item.ReservedQuantity);
            Assert.Equal(7, item.AvailableQuantity);
        }
        else
        {
            Assert.Equal(ReservationStatus.Released, reservation.Status);
            Assert.Equal(10, item.OnHandQuantity);
            Assert.Equal(0, item.ReservedQuantity);
            Assert.Equal(10, item.AvailableQuantity);
        }
    }

    [SqlServerFact]
    public async Task End_to_end_transfer_active_warehouse_availability_and_read_queries()
    {
        var (database, services) = await shared.ResetAsync();
        var (productId, variantId) = await SeedCatalogProductWithVariantAsync(database);

        await using var scope = services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var availability = scope.ServiceProvider.GetRequiredService<IInventoryAvailabilityService>();

        var wh1 = (await sender.Send(new CreateWarehouseCommand("WH-01", "Cairo", "Addr 1", "Cairo", "Egypt"))).Value.Id;
        var wh2 = (await sender.Send(new CreateWarehouseCommand("WH-02", "Alex", "Addr 2", "Alex", "Egypt"))).Value.Id;

        await sender.Send(new ReceiveStockCommand(productId, variantId, wh1, 15, "PO-100", "admin-1", LowStockThreshold: 10));
        var transfer = await sender.Send(new TransferStockCommand(productId, variantId, wh1, wh2, 6, "Rebalance", "admin-1"));
        Assert.True(transfer.IsSuccess);

        // Both active -> total available is 9 + 6 = 15.
        var batch = await availability.GetAvailabilityAsync([productId], default);
        Assert.Equal(15, batch[new ProductStockKey(productId, variantId)].TotalAvailable);

        // Deactivate WH-02 -> public availability drops to 9 (WH-01 only).
        await sender.Send(new SetWarehouseActiveCommand(wh2, false));
        var afterDeactivate = await availability.GetProductAvailabilityAsync(productId, default);
        Assert.Equal(9, afterDeactivate.TotalAvailable);
        Assert.True(afterDeactivate.IsInStock);

        // WH-01 has 9 available <= threshold 10 -> appears in low-stock query.
        var lowStock = await sender.Send(new GetLowStockItems(new LowStockSearch()));
        Assert.True(lowStock.IsSuccess);
        Assert.Single(lowStock.Value.Items);
        Assert.Equal(9, lowStock.Value.Items[0].AvailableQuantity);

        // Movements history records StockIn + TransferOut + TransferIn = 3 movements.
        var movements = await sender.Send(new GetStockMovements(new StockMovementSearch(ProductId: productId)));
        Assert.True(movements.IsSuccess);
        Assert.Equal(3, movements.Value.TotalCount);
    }

    private static async Task<(Guid ProductId, Guid VariantId)> SeedCatalogProductWithVariantAsync(SqlServerTestDatabase database)
    {
        await using var catalog = database.CreateContext();
        var product = CatalogTestData.CreateProduct("INV-TEST-PROD");
        var variant = CatalogTestData.CreateVariant(product, "INV-TEST-VAR");
        product.AddVariant(variant);
        catalog.Products.Add(product);
        await catalog.SaveChangesAsync();
        return (product.Id.Value, variant.Id.Value);
    }

    private static ServiceProvider CreateServices(SqlServerTestDatabase database)
    {
        var services = new ServiceCollection();
        services.AddInventoryApplication();
        services.AddInventoryInfrastructure(database.ConnectionString);
        services.AddCatalogPersistence(database.ConnectionString);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static async Task MigrateInventoryAsync(ServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
    }
}
