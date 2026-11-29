using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Orders.ValueObjects;
using NorthStar.Persistence.Orders.Entities;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class CheckoutIdempotencyRecordConfiguration : IEntityTypeConfiguration<CheckoutIdempotencyRecord>
{
    public void Configure(EntityTypeBuilder<CheckoutIdempotencyRecord> builder)
    {
        builder.ToTable("CheckoutIdempotencyRecords", table =>
        {
            table.HasCheckConstraint("CK_CheckoutIdempotencyRecords_Status", "[Status] IN (1, 2, 3)");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).ValueGeneratedNever();
        builder.Property(r => r.CustomerId).HasMaxLength(CustomerId.MaxLength)
            .UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(r => r.IdempotencyKey).HasMaxLength(128)
            .UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(r => r.RequestHash).HasMaxLength(64).IsUnicode(false).IsRequired();
        builder.Property(r => r.Status).HasConversion<int>().IsRequired();
        builder.Property(r => r.OrderId);
        builder.Property(r => r.ResponsePayload);
        builder.Property(r => r.CreatedAt).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(r => r.UpdatedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(r => r.ExpiresAt).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasIndex(r => new { r.CustomerId, r.IdempotencyKey }, "UX_CheckoutIdempotency_Customer_Key").IsUnique();
        builder.HasIndex(r => r.ExpiresAt, "IX_CheckoutIdempotency_ExpiresAt");
    }
}
