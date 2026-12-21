using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class StockReservationConfiguration : IEntityTypeConfiguration<StockReservation>
{
    public void Configure(EntityTypeBuilder<StockReservation> builder)
    {
        builder.ToTable("StockReservations", table =>
        {
            table.HasCheckConstraint("CK_StockReservations_OrderId", "[OrderId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_StockReservations_ExpiresAt", "[ExpiresAt] > [CreatedAt]");
            table.HasCheckConstraint("CK_StockReservations_Status", "[Status] IN (1, 2, 3, 4)");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasConversion(InventoryConverters.StockReservationId).ValueGeneratedNever();
        builder.Property(r => r.OrderId).IsRequired();
        builder.Property(r => r.Status).HasConversion<int>().IsRequired();
        builder.Property(r => r.CreatedBy).HasConversion(InventoryConverters.StockActor)
            .HasMaxLength(StockActor.MaxLength).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(r => r.CreatedAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(r => r.ExpiresAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(r => r.ReleasedAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(r => r.FulfilledAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(r => r.ExpiredAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(r => r.UpdatedAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(r => r.ReleaseReason).HasMaxLength(500);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasMany(r => r.Items)
            .WithOne()
            .HasForeignKey(i => i.ReservationId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(r => r.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);

        // Prevents duplicate active or fulfilled reservations for the same order under concurrent requests.
        builder.HasIndex(r => r.OrderId, "UX_StockReservations_OrderId_ActiveOrFulfilled")
            .IsUnique()
            .HasFilter("[Status] IN (1, 3)");

        builder.HasIndex(r => r.OrderId, "IX_StockReservations_OrderId");

        builder.HasIndex(r => r.ExpiresAt, "IX_StockReservations_Active_ExpiresAt")
            .HasFilter("[Status] = 1");

        builder.Ignore(r => r.DomainEvents);
    }
}
