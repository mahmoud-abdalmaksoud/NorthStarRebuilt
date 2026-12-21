using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class ProcessedPaymentEventConfiguration : IEntityTypeConfiguration<ProcessedPaymentEvent>
{
    public void Configure(EntityTypeBuilder<ProcessedPaymentEvent> builder)
    {
        builder.ToTable("ProcessedPaymentEvents");
        builder.HasKey(e => new { e.Provider, e.ProviderEventId });
        builder.Property(e => e.Provider).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(e => e.ProviderEventId).HasMaxLength(128).IsUnicode(false).IsRequired();
        builder.Property(e => e.EventType).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(e => e.OrderId);
        builder.Property(e => e.ProcessedAt).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
    }
}
