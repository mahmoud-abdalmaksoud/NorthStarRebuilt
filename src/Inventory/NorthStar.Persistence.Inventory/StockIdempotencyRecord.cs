using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace NorthStar.Persistence.Inventory;

public sealed class StockIdempotencyRecord
{
    public Guid Id { get; set; }
    public string OperationScope { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string ResponseJson { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
}

internal sealed class StockIdempotencyRecordConfiguration : IEntityTypeConfiguration<StockIdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<StockIdempotencyRecord> builder)
    {
        builder.ToTable("StockIdempotencyRecords");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.OperationScope).HasMaxLength(64).IsRequired();
        builder.Property(r => r.IdempotencyKey).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(r => r.ResponseJson).IsRequired();
        builder.Property(r => r.CreatedAtUtc).IsRequired();

        builder.HasIndex(r => new { r.OperationScope, r.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("UX_StockIdempotencyRecords_Scope_Key");
        builder.HasIndex(r => r.CreatedAtUtc).HasDatabaseName("IX_StockIdempotencyRecords_CreatedAt");
    }
}
