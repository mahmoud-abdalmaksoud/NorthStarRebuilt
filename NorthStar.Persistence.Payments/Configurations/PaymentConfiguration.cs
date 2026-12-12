using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Payments;
using NorthStar.Domain.Payments.ValueObjects;

namespace NorthStar.Persistence.Payments.Configurations;

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        builder.ToTable("Payments", table =>
        {
            table.HasCheckConstraint("CK_Payments_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_Payments_OrderId", "[OrderId] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_Payments_Status", "[Status] IN (1, 2, 3, 4, 5, 6, 7)");
            table.HasCheckConstraint("CK_Payments_PaymentMethod", "[PaymentMethod] IN (1, 2)");
            table.HasCheckConstraint("CK_Payments_Amount", "[Amount] > 0");
            table.HasCheckConstraint("CK_Payments_FailureCount", "[FailureCount] >= 0");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasConversion(PaymentConverters.PaymentId).ValueGeneratedNever();
        builder.Property(p => p.OrderId).IsRequired();
        builder.Property(p => p.OrderNumber).HasMaxLength(Payment.OrderNumberMaxLength).IsUnicode(false).IsRequired();
        builder.Property(p => p.CustomerId).HasMaxLength(Payment.CustomerIdMaxLength)
            .UseCollation("Latin1_General_100_BIN2").IsRequired();
        builder.Property(p => p.Provider).HasMaxLength(Payment.ProviderMaxLength).IsUnicode(false).IsRequired();
        builder.Property(p => p.PaymentMethod).HasConversion<int>().HasDefaultValue(Domain.Payments.Enums.PaymentMethod.Stripe).IsRequired();
        builder.Property(p => p.Status).HasConversion<int>().IsRequired();
        builder.Property(p => p.Currency).HasConversion(PaymentConverters.Currency)
            .HasMaxLength(Currency.CodeLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property<decimal>(Payment.AmountFieldName).HasColumnName("Amount").HasPrecision(18, 2).IsRequired();

        builder.Property(p => p.ExternalSessionId).HasMaxLength(Payment.ExternalIdMaxLength).IsUnicode(false);
        builder.Property(p => p.ExternalPaymentIntentId).HasMaxLength(Payment.ExternalIdMaxLength).IsUnicode(false);
        builder.Property(p => p.ExternalRefundId).HasMaxLength(Payment.ExternalIdMaxLength).IsUnicode(false);
        builder.Property(p => p.CheckoutUrl).HasMaxLength(Payment.CheckoutUrlMaxLength);

        builder.Property(p => p.FailureCode).HasMaxLength(Payment.FailureCodeMaxLength).IsUnicode(false);
        builder.Property(p => p.FailureReason).HasMaxLength(Payment.ReasonMaxLength);
        builder.Property(p => p.FailureCount).IsRequired();

        builder.Property(p => p.CreatedAt).HasConversion(PaymentConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(p => p.UpdatedAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.ExpiresAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.CompletedAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.FailedAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.ExpiredAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.CancelledAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(p => p.RefundedAt).HasConversion(PaymentConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasIndex(p => p.ExternalSessionId, "UX_Payments_ExternalSessionId")
            .IsUnique()
            .HasFilter("[ExternalSessionId] IS NOT NULL");
        builder.HasIndex(p => p.OrderId, "UX_Payments_OrderId_Active")
            .IsUnique()
            .HasFilter("[Status] IN (1, 2)");
        builder.HasIndex(p => p.ExternalPaymentIntentId, "IX_Payments_ExternalPaymentIntentId")
            .HasFilter("[ExternalPaymentIntentId] IS NOT NULL");
        builder.HasIndex(p => new { p.OrderId, p.CreatedAt }, "IX_Payments_OrderId_CreatedAt")
            .IsDescending(false, true);
        builder.HasIndex(p => new { p.CustomerId, p.CreatedAt }, "IX_Payments_CustomerId_CreatedAt")
            .IsDescending(false, true);

        builder.Ignore(p => p.Amount);
        builder.Ignore(p => p.PaymentReference);
        builder.Ignore(p => p.DomainEvents);
    }
}
