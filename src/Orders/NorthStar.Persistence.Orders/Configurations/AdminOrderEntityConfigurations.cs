using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class OrderShipmentConfiguration : IEntityTypeConfiguration<OrderShipment>
{
    public void Configure(EntityTypeBuilder<OrderShipment> builder)
    {
        builder.ToTable("OrderShipments");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.WarehouseId).IsRequired();
        builder.Property(x => x.WarehouseCode).HasMaxLength(64).IsRequired();
        builder.Property(x => x.WarehouseName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Carrier).HasMaxLength(100);
        builder.Property(x => x.TrackingNumber).HasMaxLength(128);
        builder.Property(x => x.UntrackedReason).HasMaxLength(300);
        builder.Property(x => x.ItemsJson).IsRequired();
        builder.Property(x => x.DispatchedByActorId).HasMaxLength(128);
        builder.Property(x => x.DeliveredByActorId).HasMaxLength(128);
        builder.Property(x => x.CreatedAtUtc).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.DispatchedAtUtc).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(x => x.DeliveredAtUtc).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(x => x.RowVersion).IsRowVersion();

        builder.HasIndex(x => new { x.OrderId, x.WarehouseId }, "UX_OrderShipments_Order_Warehouse").IsUnique();
        builder.HasIndex(x => x.OrderId, "IX_OrderShipments_OrderId");
    }
}

internal sealed class OrderNoteConfiguration : IEntityTypeConfiguration<OrderNote>
{
    public void Configure(EntityTypeBuilder<OrderNote> builder)
    {
        builder.ToTable("OrderNotes");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.Body).HasMaxLength(2000).IsRequired();
        builder.Property(x => x.AuthorActorId).HasMaxLength(128).IsRequired();
        builder.Property(x => x.AuthorDisplayName).HasMaxLength(150);
        builder.Property(x => x.CreatedAtUtc).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.HasIndex(x => new { x.OrderId, x.CreatedAtUtc }, "IX_OrderNotes_Order_Created").IsDescending(false, true);
    }
}

internal sealed class OrderTimelineEventConfiguration : IEntityTypeConfiguration<OrderTimelineEvent>
{
    public void Configure(EntityTypeBuilder<OrderTimelineEvent> builder)
    {
        builder.ToTable("OrderTimelineEvents");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.EventType).HasMaxLength(64).IsRequired();
        builder.Property(x => x.FromStatus).HasMaxLength(64);
        builder.Property(x => x.ToStatus).HasMaxLength(64);
        builder.Property(x => x.Summary).HasMaxLength(600).IsRequired();
        builder.Property(x => x.ActorId).HasMaxLength(128);
        builder.Property(x => x.ActorDisplayName).HasMaxLength(150);
        builder.Property(x => x.OccurredAtUtc).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.HasIndex(x => new { x.OrderId, x.OccurredAtUtc }, "IX_OrderTimelineEvents_Order_Occurred");
    }
}

internal sealed class OrderReturnConfiguration : IEntityTypeConfiguration<OrderReturn>
{
    public void Configure(EntityTypeBuilder<OrderReturn> builder)
    {
        builder.ToTable("OrderReturns");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(x => x.ActorId).HasMaxLength(128).IsRequired();
        builder.Property(x => x.ActorDisplayName).HasMaxLength(150);
        builder.Property(x => x.CreatedAtUtc).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();

        builder.HasMany(x => x.Items)
            .WithOne()
            .HasForeignKey(i => i.OrderReturnId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.OrderId, x.IdempotencyKey }, "UX_OrderReturns_Order_IdempotencyKey").IsUnique();
    }
}

internal sealed class OrderReturnItemConfiguration : IEntityTypeConfiguration<OrderReturnItem>
{
    public void Configure(EntityTypeBuilder<OrderReturnItem> builder)
    {
        builder.ToTable("OrderReturnItems", table =>
            table.HasCheckConstraint("CK_OrderReturnItems_Quantity", "[Quantity] > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderReturnId).IsRequired();
        builder.Property(x => x.OrderItemId).IsRequired();
        builder.Property(x => x.ProductId).IsRequired();
        builder.Property(x => x.ProductName).HasMaxLength(200).IsRequired();
        builder.Property(x => x.EffectiveSku).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Condition).HasMaxLength(32).IsRequired();
        builder.Property(x => x.RestockError).HasMaxLength(500);
        builder.HasIndex(x => x.OrderItemId, "IX_OrderReturnItems_OrderItemId");
    }
}

internal sealed class OrderPendingFollowUpConfiguration : IEntityTypeConfiguration<OrderPendingFollowUp>
{
    public void Configure(EntityTypeBuilder<OrderPendingFollowUp> builder)
    {
        builder.ToTable("OrderPendingFollowUps");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.Kind).HasMaxLength(64).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(32).IsRequired();
        builder.Property(x => x.TargetReference).HasMaxLength(200);
        builder.Property(x => x.LastError).HasMaxLength(1000);
        builder.Property(x => x.CreatedAtUtc).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.LastAttemptedAtUtc).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(x => x.ResolvedAtUtc).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.HasIndex(x => new { x.OrderId, x.Status }, "IX_OrderPendingFollowUps_Order_Status");
    }
}
