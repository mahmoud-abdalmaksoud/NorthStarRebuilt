using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Inventory.Outbox;

namespace NorthStar.Persistence.Inventory.Configurations;

internal sealed class InventoryOutboxMessageConfiguration : IEntityTypeConfiguration<InventoryOutboxMessage>
{
    public void Configure(EntityTypeBuilder<InventoryOutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.EventType).HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.OccurredAt).HasConversion(InventoryConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.ProcessedAt).HasConversion(InventoryConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(m => m.RetryCount).IsRequired();
        builder.Property(m => m.Error).HasMaxLength(2000);

        builder.HasIndex(m => m.OccurredAt)
            .HasFilter("[ProcessedAt] IS NULL")
            .HasDatabaseName("IX_OutboxMessages_Unprocessed");
    }
}
