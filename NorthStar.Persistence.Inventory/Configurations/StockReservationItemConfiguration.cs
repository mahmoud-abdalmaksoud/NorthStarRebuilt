using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Inventory;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class StockReservationItemConfiguration : IEntityTypeConfiguration<StockReservationItem>
{
    public void Configure(EntityTypeBuilder<StockReservationItem> builder)
    {
        builder.ToTable("StockReservationItems", table =>
        {
            table.HasCheckConstraint("CK_StockReservationItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockReservationItems_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockReservationItems_Quantity", "[Quantity] > 0");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasConversion(InventoryConverters.StockReservationItemId).ValueGeneratedNever();
        builder.Property(i => i.ReservationId).HasConversion(InventoryConverters.StockReservationId).IsRequired();
        builder.Property(i => i.InventoryItemId).HasConversion(InventoryConverters.InventoryItemId).IsRequired();
        builder.Property(i => i.ProductId).IsRequired();
        builder.Property(i => i.ProductVariantId).IsRequired(false);
        builder.Property(i => i.WarehouseId).HasConversion(InventoryConverters.WarehouseId).IsRequired();
        builder.Property(i => i.Quantity).IsRequired();

        builder.HasOne<InventoryItem>()
            .WithMany()
            .HasForeignKey(i => i.InventoryItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(i => i.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(i => new { i.ReservationId, i.InventoryItemId })
            .IsUnique()
            .HasDatabaseName("UX_StockReservationItems_Reservation_InventoryItem");

        builder.HasIndex(i => i.InventoryItemId)
            .HasDatabaseName("IX_StockReservationItems_InventoryItemId");
    }
}
