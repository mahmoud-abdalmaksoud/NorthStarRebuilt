using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Persistence.Payments.Entities;

namespace NorthStar.Persistence.Payments.Configurations;

internal sealed class PaymentTransactionConfiguration : IEntityTypeConfiguration<PaymentTransaction>
{
    public void Configure(EntityTypeBuilder<PaymentTransaction> builder)
    {
        builder.ToTable("PaymentTransactions", table =>
            table.HasCheckConstraint("CK_PaymentTransactions_Amount", "[Amount] > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PaymentId).IsRequired();
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.CustomerId).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(x => x.TransactionType).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Provider).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.Property(x => x.ProviderTransactionId).HasMaxLength(200).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(x => x.Amount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.ProviderOccurredAtUtc).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();

        builder.HasIndex(x => x.ProviderTransactionId, "UX_PaymentTransactions_ProviderTransactionId").IsUnique();
        builder.HasIndex(x => x.OrderId, "IX_PaymentTransactions_OrderId");
        builder.HasIndex(x => new { x.CustomerId, x.ProviderOccurredAtUtc }, "IX_PaymentTransactions_Customer_Occurred");
        builder.HasIndex(x => new { x.TransactionType, x.ProviderOccurredAtUtc }, "IX_PaymentTransactions_Type_Occurred");
    }
}

internal sealed class RefundOperationConfiguration : IEntityTypeConfiguration<RefundOperation>
{
    public void Configure(EntityTypeBuilder<RefundOperation> builder)
    {
        builder.ToTable("RefundOperations", table =>
            table.HasCheckConstraint("CK_RefundOperations_Amount", "[Amount] > 0"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.PaymentId).IsRequired();
        builder.Property(x => x.OrderId).IsRequired();
        builder.Property(x => x.IdempotencyKey).HasMaxLength(128).UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(x => x.Amount).HasPrecision(18, 2).IsRequired();
        builder.Property(x => x.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Status).HasMaxLength(32).IsRequired();
        builder.Property(x => x.ProviderRefundId).HasMaxLength(200);
        builder.Property(x => x.ErrorCode).HasMaxLength(128);
        builder.Property(x => x.ErrorMessage).HasMaxLength(1000);
        builder.Property(x => x.ActorId).HasMaxLength(128);
        builder.Property(x => x.TraceId).HasMaxLength(128);
        builder.Property(x => x.CreatedAtUtc).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();

        builder.HasIndex(x => x.IdempotencyKey, "UX_RefundOperations_IdempotencyKey").IsUnique();
        builder.HasIndex(x => x.OrderId, "IX_RefundOperations_OrderId");
        builder.HasIndex(x => x.Status, "IX_RefundOperations_Status");
    }
}

internal sealed class ReconciliationCheckpointConfiguration : IEntityTypeConfiguration<ReconciliationCheckpoint>
{
    public void Configure(EntityTypeBuilder<ReconciliationCheckpoint> builder)
    {
        builder.ToTable("ReconciliationCheckpoints");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Provider).HasMaxLength(32).IsUnicode(false).IsRequired();
        builder.Property(x => x.LastReconciledAtUtc).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(x => x.Cursor).HasMaxLength(200);
        builder.Property(x => x.Status).HasMaxLength(32).IsRequired();
        builder.Property(x => x.Notes).HasMaxLength(1000);
        builder.HasIndex(x => x.Provider, "UX_ReconciliationCheckpoints_Provider").IsUnique();
    }
}
