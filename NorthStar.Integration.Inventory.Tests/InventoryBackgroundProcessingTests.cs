using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Inventory;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Infrastructure.Inventory.Background;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using Xunit;

namespace NorthStar.Integration.Inventory.Tests;

public sealed class InventoryBackgroundProcessingTests
{
    [SqlServerFact]
    public async Task Outbox_processor_and_expiration_command_publish_events_idempotently()
    {
        await using var database = await SqlServerTestDatabase.CreateAsync();
        await using (var catalog = database.CreateContext())
        {
            var product = CatalogTestData.CreateProduct("BG-PROD");
            var variant = CatalogTestData.CreateVariant(product, "BG-VAR");
            product.AddVariant(variant);
            catalog.Products.Add(product);
            await catalog.SaveChangesAsync();

            var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 11, 28, 16, 0, 0, TimeSpan.Zero));
            var recorder = new RecordedEvents();

            var services = new ServiceCollection();
            services.AddSingleton<TimeProvider>(clock);
            services.AddSingleton(recorder);
            services.AddSingleton<INotificationHandler<StockReservedIntegrationEvent>>(recorder);
            services.AddSingleton<INotificationHandler<LowStockThresholdReachedIntegrationEvent>>(recorder);
            services.AddSingleton<INotificationHandler<ReservationExpiredIntegrationEvent>>(recorder);
            services.AddInventoryApplication(new InventoryOptions
            {
                DefaultReservationTtlMinutes = 10,
                EnableBackgroundWorkers = false
            });
            services.AddInventoryInfrastructure(database.ConnectionString);
            services.AddCatalogPersistence(database.ConnectionString);

            await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            await using (var migrateScope = provider.CreateAsyncScope())
                await migrateScope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();

            Guid warehouseId;
            Guid reservationId;
            var orderId = Guid.NewGuid();
            await using (var scope = provider.CreateAsyncScope())
            {
                var sender = scope.ServiceProvider.GetRequiredService<ISender>();
                warehouseId = (await sender.Send(new CreateWarehouseCommand("WH-BG", "BG Hub", "1 St", "Cairo", "Egypt"))).Value.Id;
                await sender.Send(new ReceiveStockCommand(product.Id.Value, variant.Id.Value, warehouseId, 5, "Seed", "admin-1", LowStockThreshold: 2));

                var reserved = await sender.Send(new ReserveStockCommand(
                    orderId,
                    [new ReserveStockLineCommand(product.Id.Value, variant.Id.Value, 4, warehouseId)],
                    "order-svc"));
                Assert.True(reserved.IsSuccess);
                reservationId = reserved.Value.Id;
            }

            // Outbox processor publishes StockReserved + LowStockThresholdReached exactly once.
            var processor = provider.GetRequiredService<InventoryOutboxProcessor>();
            var publishedFirst = await processor.ProcessBatchAsync(50, default);
            Assert.Equal(2, publishedFirst);
            Assert.Contains(recorder.Events, e => e is StockReservedIntegrationEvent r && r.ReservationId == reservationId);
            Assert.Contains(recorder.Events, e => e is LowStockThresholdReachedIntegrationEvent l && l.AvailableQuantity == 1);

            // Second pass is a no-op (no duplicate publishing).
            Assert.Equal(0, await processor.ProcessBatchAsync(50, default));

            // Advance past 10-minute TTL and run expiration sweep.
            clock.Advance(TimeSpan.FromMinutes(11));
            await using (var expireScope = provider.CreateAsyncScope())
            {
                var sweep = await expireScope.ServiceProvider.GetRequiredService<ISender>()
                    .Send(new ExpireReservationsCommand(50));
                Assert.True(sweep.IsSuccess);
                Assert.Equal(1, sweep.Value.ExpiredCount);
            }

            // Outbox processor publishes ReservationExpiredIntegrationEvent.
            var publishedExpired = await processor.ProcessBatchAsync(50, default);
            Assert.Equal(1, publishedExpired);
            Assert.Contains(recorder.Events, e => e is ReservationExpiredIntegrationEvent ex && ex.OrderId == orderId);

            // Verify final DB state: all outbox messages marked processed, stock restored, reservation Expired.
            await using var verifyScope = provider.CreateAsyncScope();
            var db = verifyScope.ServiceProvider.GetRequiredService<InventoryDbContext>();
            Assert.All(await db.OutboxMessages.AsNoTracking().ToListAsync(), m => Assert.NotNull(m.ProcessedAt));
            var item = await db.InventoryItems.AsNoTracking().SingleAsync();
            Assert.Equal(5, item.OnHandQuantity);
            Assert.Equal(0, item.ReservedQuantity);
            Assert.Equal(5, item.AvailableQuantity);
            var reservation = await db.StockReservations.AsNoTracking().SingleAsync();
            Assert.Equal(ReservationStatus.Expired, reservation.Status);
            Assert.NotNull(reservation.ExpiredAt);
        }
    }

    private sealed class ControllableTimeProvider(DateTimeOffset initial) : TimeProvider
    {
        private DateTimeOffset _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class RecordedEvents :
        INotificationHandler<StockReservedIntegrationEvent>,
        INotificationHandler<LowStockThresholdReachedIntegrationEvent>,
        INotificationHandler<ReservationExpiredIntegrationEvent>
    {
        public List<INotification> Events { get; } = [];

        public Task Handle(StockReservedIntegrationEvent notification, CancellationToken cancellationToken)
        {
            Events.Add(notification);
            return Task.CompletedTask;
        }

        public Task Handle(LowStockThresholdReachedIntegrationEvent notification, CancellationToken cancellationToken)
        {
            Events.Add(notification);
            return Task.CompletedTask;
        }

        public Task Handle(ReservationExpiredIntegrationEvent notification, CancellationToken cancellationToken)
        {
            Events.Add(notification);
            return Task.CompletedTask;
        }
    }
}
