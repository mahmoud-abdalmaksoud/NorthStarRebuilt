using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class StockMovementConfiguration : IEntityTypeConfiguration<StockMovement>
{
    public void Configure(EntityTypeBuilder<StockMovement> builder)
    {
        builder.ToTable("StockMovements", table =>
        {
            table.HasCheckConstraint("CK_StockMovements_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockMovements_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockMovements_ReferenceId", "[ReferenceId] IS NULL OR [ReferenceId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockMovements_Quantity", "[Quantity] > 0");
            table.HasCheckConstraint("CK_StockMovements_OnHandAfter", "[OnHandAfter] >= 0");
            table.HasCheckConstraint("CK_StockMovements_ReservedAfter", "[ReservedAfter] >= 0");
            table.HasCheckConstraint("CK_StockMovements_AvailableAfter", "[OnHandAfter] >= [ReservedAfter]");
        });

        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).HasConversion(InventoryConverters.StockMovementId).ValueGeneratedNever();
        builder.Property(m => m.InventoryItemId).HasConversion(InventoryConverters.InventoryItemId).IsRequired();
        builder.Property(m => m.ProductId).IsRequired();
        builder.Property(m => m.ProductVariantId).IsRequired(false);
        builder.Property(m => m.WarehouseId).HasConversion(InventoryConverters.WarehouseId).IsRequired();
        builder.Property(m => m.MovementType).HasConversion<int>().IsRequired();
        builder.Property(m => m.Quantity).IsRequired();
        builder.Property(m => m.OnHandDelta).IsRequired();
        builder.Property(m => m.ReservedDelta).IsRequired();
        builder.Property(m => m.OnHandAfter).IsRequired();
        builder.Property(m => m.ReservedAfter).IsRequired();
        builder.Property(m => m.ReferenceId).IsRequired(false);
        builder.Property(m => m.ReferenceType).HasConversion<int>().IsRequired();
        builder.Property(m => m.Reason).HasMaxLength(500).IsRequired();
        builder.Property(m => m.OccurredAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.ActorId).HasConversion(InventoryConverters.StockActor)
            .HasMaxLength(StockActor.MaxLength).UseCollation("Latin1_General_100_BIN2").IsRequired();

        builder.HasOne<InventoryItem>()
            .WithMany()
            .HasForeignKey(m => m.InventoryItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(m => m.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(m => new { m.ProductId, m.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_StockMovements_ProductId_OccurredAt");

        builder.HasIndex(m => new { m.InventoryItemId, m.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_StockMovements_InventoryItemId_OccurredAt");

        builder.HasIndex(m => new { m.WarehouseId, m.OccurredAt })
            .IsDescending(false, true)
            .HasDatabaseName("IX_StockMovements_WarehouseId_OccurredAt");

        builder.HasIndex(m => m.ReferenceId)
            .HasFilter("[ReferenceId] IS NOT NULL")
            .HasDatabaseName("IX_StockMovements_ReferenceId");
    }
}
