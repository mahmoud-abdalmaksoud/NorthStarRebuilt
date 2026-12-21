using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Catalog.Outbox;

namespace NorthStar.Persistence.Catalog.Configurations;

internal sealed class CatalogSearchOutboxMessageConfiguration : IEntityTypeConfiguration<CatalogSearchOutboxMessage>
{
    public void Configure(EntityTypeBuilder<CatalogSearchOutboxMessage> builder)
    {
        builder.ToTable("CatalogSearchOutboxMessages");
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.ProductId).IsRequired();
        builder.Property(m => m.EventType).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(m => m.Reason).HasMaxLength(100).IsUnicode(false).IsRequired();
        builder.Property(m => m.ExpectedVersion).HasMaxLength(64).IsUnicode(false);
        builder.Property(m => m.OccurredAt).HasConversion(CatalogConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.NextAttemptAt).HasConversion(CatalogConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(m => m.ProcessedAt).HasConversion(CatalogConverters.UtcDateTime).HasPrecision(7);
        builder.Property(m => m.RetryCount).IsRequired();
        builder.Property(m => m.MaxRetries).IsRequired();
        builder.Property(m => m.LastError).HasMaxLength(2000);

        builder.HasIndex(m => new { m.NextAttemptAt, m.OccurredAt })
            .HasFilter("[ProcessedAt] IS NULL")
            .HasDatabaseName("IX_CatalogSearchOutboxMessages_Pending");

        builder.HasIndex(m => new { m.ProductId, m.ProcessedAt })
            .HasDatabaseName("IX_CatalogSearchOutboxMessages_ProductId");
    }
}
