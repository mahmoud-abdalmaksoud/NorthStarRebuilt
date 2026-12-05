using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Payments.Outbox;

namespace NorthStar.Persistence.Payments.Configurations;

internal sealed class PaymentOutboxMessageConfiguration : IEntityTypeConfiguration<PaymentOutboxMessage>
{
    public void Configure(EntityTypeBuilder<PaymentOutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.EventType).HasMaxLength(200).IsUnicode(false).IsRequired();
        builder.Property(m => m.Payload).IsRequired();
        builder.Property(m => m.OccurredAt).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.ProcessedAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(m => m.RetryCount).IsRequired();
        builder.Property(m => m.LastError).HasMaxLength(1000);

        builder.HasIndex(m => new { m.ProcessedAt, m.OccurredAt }, "IX_PaymentsOutboxMessages_Pending")
            .HasFilter("[ProcessedAt] IS NULL");
    }
}
