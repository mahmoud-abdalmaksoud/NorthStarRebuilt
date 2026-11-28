using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Inventory;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class InventoryItemConfiguration : IEntityTypeConfiguration<InventoryItem>
{
    internal const string AvailableQuantityShadowProperty = "AvailableQuantityColumn";

    public void Configure(EntityTypeBuilder<InventoryItem> builder)
    {
        builder.ToTable("InventoryItems", table =>
        {
            table.HasCheckConstraint("CK_InventoryItems_ProductId", "[ProductId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_InventoryItems_ProductVariantId", "[ProductVariantId] IS NULL OR [ProductVariantId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_InventoryItems_OnHandQuantity", "[OnHandQuantity] >= 0");
            table.HasCheckConstraint("CK_InventoryItems_ReservedQuantity", "[ReservedQuantity] >= 0");
            table.HasCheckConstraint("CK_InventoryItems_AvailableQuantity", "[OnHandQuantity] >= [ReservedQuantity]");
            table.HasCheckConstraint("CK_InventoryItems_LowStockThreshold", "[LowStockThreshold] IS NULL OR [LowStockThreshold] >= 0");
        });

        builder.HasKey(i => i.Id);
        builder.Property(i => i.Id).HasConversion(InventoryConverters.InventoryItemId).ValueGeneratedNever();
        builder.Property(i => i.ProductId).IsRequired();
        builder.Property(i => i.ProductVariantId).IsRequired(false);
        builder.Property(i => i.WarehouseId).HasConversion(InventoryConverters.WarehouseId).IsRequired();
        builder.Property(i => i.OnHandQuantity).IsRequired();
        builder.Property(i => i.ReservedQuantity).IsRequired();
        builder.Ignore(i => i.AvailableQuantity);
        builder.Property<int>(AvailableQuantityShadowProperty)
            .HasColumnName("AvailableQuantity")
            .HasComputedColumnSql("[OnHandQuantity] - [ReservedQuantity]", stored: true);
        builder.Property(i => i.LowStockThreshold).IsRequired(false);
        builder.Property(i => i.CreatedAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(i => i.UpdatedAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasOne<Warehouse>()
            .WithMany()
            .HasForeignKey(i => i.WarehouseId)
            .OnDelete(DeleteBehavior.Restrict);

        // Two filtered unique indexes strictly enforce one stock record per (Product, Variant?, Warehouse) on SQL Server.
        builder.HasIndex(i => new { i.ProductId, i.WarehouseId })
            .IsUnique()
            .HasFilter("[ProductVariantId] IS NULL")
            .HasDatabaseName("UX_InventoryItems_Standalone");

        builder.HasIndex(i => new { i.ProductId, i.ProductVariantId, i.WarehouseId })
            .IsUnique()
            .HasFilter("[ProductVariantId] IS NOT NULL")
            .HasDatabaseName("UX_InventoryItems_Variant");

        builder.HasIndex(i => new { i.ProductId, i.ProductVariantId })
            .HasDatabaseName("IX_InventoryItems_Product_Variant");

        builder.HasIndex("WarehouseId", AvailableQuantityShadowProperty)
            .HasDatabaseName("IX_InventoryItems_WarehouseId_Available");

        builder.Ignore(i => i.DomainEvents);
    }
}
