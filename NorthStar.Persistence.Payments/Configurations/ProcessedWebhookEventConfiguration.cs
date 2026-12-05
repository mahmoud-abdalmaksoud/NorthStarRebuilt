using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Payments.Entities;

namespace NorthStar.Persistence.Payments.Configurations;

internal sealed class ProcessedWebhookEventConfiguration : IEntityTypeConfiguration<ProcessedWebhookEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedWebhookEvent> builder)
    {
        builder.ToTable("ProcessedWebhookEvents");
        builder.HasKey(e => new { e.Provider, e.ProviderEventId });
        builder.Property(e => e.Provider).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(e => e.ProviderEventId).HasMaxLength(128).IsUnicode(false).IsRequired();
        builder.Property(e => e.EventType).HasMaxLength(128).IsUnicode(false).IsRequired();
        builder.Property(e => e.PaymentId);
        builder.Property(e => e.OrderId);
        builder.Property(e => e.Outcome).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.Property(e => e.ProcessedAt).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();

        builder.HasIndex(e => e.ProcessedAt, "IX_ProcessedWebhookEvents_ProcessedAt");
    }
}
