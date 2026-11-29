using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Orders.Outbox;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class OrderOutboxMessageConfiguration : IEntityTypeConfiguration<OrderOutboxMessage>
{
    public void Configure(EntityTypeBuilder<OrderOutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.EventType).HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.OccurredAt).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.ProcessedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(m => m.RetryCount).IsRequired();
        builder.Property(m => m.Error).HasMaxLength(2000);

        builder.HasIndex(m => m.OccurredAt)
            .HasFilter("[ProcessedAt] IS NULL")
            .HasDatabaseName("IX_OutboxMessages_Unprocessed");
    }
}
