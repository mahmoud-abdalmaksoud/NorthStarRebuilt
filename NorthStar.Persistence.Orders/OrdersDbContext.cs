using Microsoft.EntityFrameworkCore;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.Common;
using NorthStar.Persistence.Orders.Entities;
using NorthStar.Persistence.Orders.Outbox;

namespace NorthStar.Persistence.Orders;

public sealed class OrdersDbContext(DbContextOptions<OrdersDbContext> options) : DbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();
    public DbSet<OrderItem> OrderItems => Set<OrderItem>();
    public DbSet<CheckoutIdempotencyRecord> CheckoutIdempotencyRecords => Set<CheckoutIdempotencyRecord>();
    public DbSet<ProcessedPaymentEvent> ProcessedPaymentEvents => Set<ProcessedPaymentEvent>();
    public DbSet<OrderOutboxMessage> OutboxMessages => Set<OrderOutboxMessage>();
    public DbSet<OrderShipment> OrderShipments => Set<OrderShipment>();
    public DbSet<OrderNote> OrderNotes => Set<OrderNote>();
    public DbSet<OrderTimelineEvent> OrderTimelineEvents => Set<OrderTimelineEvent>();
    public DbSet<OrderReturn> OrderReturns => Set<OrderReturn>();
    public DbSet<OrderReturnItem> OrderReturnItems => Set<OrderReturnItem>();
    public DbSet<OrderPendingFollowUp> OrderPendingFollowUps => Set<OrderPendingFollowUp>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("orders");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrdersDbContext).Assembly);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RejectOrderItemMutation();
        StageOutboxMessages();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        RejectOrderItemMutation();
        StageOutboxMessages();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void RejectOrderItemMutation()
    {
        var deletedOrderIds = ChangeTracker.Entries<Order>()
            .Where(entry => entry.State == EntityState.Deleted)
            .Select(entry => entry.Entity.Id)
            .ToHashSet();

        if (ChangeTracker.Entries<OrderItem>().Any(entry =>
                entry.State == EntityState.Modified ||
                (entry.State == EntityState.Deleted && !deletedOrderIds.Contains(entry.Entity.OrderId))))
        {
            throw new InvalidOperationException("Historical order items are immutable snapshots and cannot be modified or deleted.");
        }
    }

    private void StageOutboxMessages()
    {
        var aggregates = ChangeTracker.Entries<OrdersAggregateRoot>()
            .Select(entry => entry.Entity)
            .Where(entity => entity.DomainEvents.Count > 0)
            .ToArray();

        if (aggregates.Length == 0) return;

        foreach (var aggregate in aggregates)
        {
            foreach (var domainEvent in aggregate.DomainEvents)
            {
                var outboxMessage = OrderOutboxMapper.ToOutboxMessage(domainEvent);
                if (outboxMessage is not null)
                    OutboxMessages.Add(outboxMessage);
            }

            aggregate.ClearDomainEvents();
        }
    }
}
