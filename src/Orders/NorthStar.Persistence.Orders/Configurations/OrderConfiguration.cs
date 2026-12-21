using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NorthStar.Domain.Orders;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Persistence.Orders.Configurations;

internal sealed class OrderConfiguration : IEntityTypeConfiguration<Order>
{
    public void Configure(EntityTypeBuilder<Order> builder)
    {
        builder.ToTable("Orders", table =>
        {
            table.HasCheckConstraint("CK_Orders_Id", "[Id] <> '00000000-0000-0000-0000-000000000000'");
            table.HasCheckConstraint("CK_Orders_Status", "[Status] IN (1, 2, 3, 4, 5, 6, 7, 8)");
            table.HasCheckConstraint("CK_Orders_PaymentMethod", "[PaymentMethod] IN (1, 2)");
            table.HasCheckConstraint("CK_Orders_PaymentStatus", "[PaymentStatus] IN (1, 2, 3, 4, 5, 6)");
            table.HasCheckConstraint("CK_Orders_Amounts",
                "[Subtotal] >= 0 AND [DiscountAmount] >= 0 AND [DiscountAmount] <= [Subtotal] AND [ShippingCost] >= 0 AND [TaxAmount] >= 0 AND [TotalAmount] >= 0");
        });

        builder.HasKey(o => o.Id);
        builder.Property(o => o.Id).HasConversion(OrderConverters.OrderId).ValueGeneratedNever();
        builder.Property(o => o.OrderNumber).HasConversion(OrderConverters.OrderNumber)
            .HasMaxLength(OrderNumber.MaxLength).IsUnicode(false).IsRequired();
        builder.Property(o => o.CustomerId).HasConversion(OrderConverters.CustomerId)
            .HasMaxLength(CustomerId.MaxLength).UseCollation("Latin1_General_100_BIN2").IsRequired();

        builder.Property(o => o.Status).HasConversion<int>().IsRequired();
        builder.Property(o => o.PaymentMethod).HasConversion<int>().HasDefaultValue(Domain.Orders.Enums.PaymentMethod.Stripe).IsRequired();
        builder.Property(o => o.PaymentStatus).HasConversion<int>().IsRequired();

        builder.OwnsOne(o => o.ShippingAddress, address =>
        {
            address.Property(a => a.RecipientName).HasColumnName("Shipping_RecipientName")
                .HasMaxLength(Address.RecipientNameMaxLength).IsRequired();
            address.Property(a => a.Line1).HasColumnName("Shipping_Line1")
                .HasMaxLength(Address.Line1MaxLength).IsRequired();
            address.Property(a => a.Line2).HasColumnName("Shipping_Line2")
                .HasMaxLength(Address.Line2MaxLength);
            address.Property(a => a.City).HasColumnName("Shipping_City")
                .HasMaxLength(Address.CityMaxLength).IsRequired();
            address.Property(a => a.StateOrProvince).HasColumnName("Shipping_StateOrProvince")
                .HasMaxLength(Address.StateOrProvinceMaxLength);
            address.Property(a => a.PostalCode).HasColumnName("Shipping_PostalCode")
                .HasMaxLength(Address.PostalCodeMaxLength).IsRequired();
            address.Property(a => a.Country).HasColumnName("Shipping_Country")
                .HasMaxLength(Address.CountryMaxLength).IsRequired();
            address.Property(a => a.Phone).HasColumnName("Shipping_Phone")
                .HasMaxLength(Address.PhoneMaxLength);
        });
        builder.Navigation(o => o.ShippingAddress).IsRequired();

        builder.OwnsOne(o => o.BillingAddress, address =>
        {
            address.Property(a => a.RecipientName).HasColumnName("Billing_RecipientName")
                .HasMaxLength(Address.RecipientNameMaxLength);
            address.Property(a => a.Line1).HasColumnName("Billing_Line1")
                .HasMaxLength(Address.Line1MaxLength);
            address.Property(a => a.Line2).HasColumnName("Billing_Line2")
                .HasMaxLength(Address.Line2MaxLength);
            address.Property(a => a.City).HasColumnName("Billing_City")
                .HasMaxLength(Address.CityMaxLength);
            address.Property(a => a.StateOrProvince).HasColumnName("Billing_StateOrProvince")
                .HasMaxLength(Address.StateOrProvinceMaxLength);
            address.Property(a => a.PostalCode).HasColumnName("Billing_PostalCode")
                .HasMaxLength(Address.PostalCodeMaxLength);
            address.Property(a => a.Country).HasColumnName("Billing_Country")
                .HasMaxLength(Address.CountryMaxLength);
            address.Property(a => a.Phone).HasColumnName("Billing_Phone")
                .HasMaxLength(Address.PhoneMaxLength);
        });

        builder.Property(o => o.ShippingMethodCode).HasMaxLength(ShippingSelection.MethodCodeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(o => o.ShippingMethodName).HasMaxLength(ShippingSelection.DisplayNameMaxLength).IsRequired();
        builder.Property(o => o.CouponCode).HasMaxLength(Order.CouponCodeMaxLength).IsUnicode(false);

        builder.Property(o => o.Currency).HasConversion(OrderConverters.Currency)
            .HasMaxLength(Currency.CodeLength).IsFixedLength().IsUnicode(false).IsRequired();

        builder.Property<decimal>(Order.SubtotalFieldName).HasColumnName("Subtotal").HasPrecision(18, 2).IsRequired();
        builder.Property<decimal>(Order.DiscountFieldName).HasColumnName("DiscountAmount").HasPrecision(18, 2).IsRequired();
        builder.Property<decimal>(Order.ShippingCostFieldName).HasColumnName("ShippingCost").HasPrecision(18, 2).IsRequired();
        builder.Property<decimal>(Order.TaxFieldName).HasColumnName("TaxAmount").HasPrecision(18, 2).IsRequired();
        builder.Property<decimal>(Order.TotalFieldName).HasColumnName("TotalAmount").HasPrecision(18, 2).IsRequired();

        builder.Property(o => o.ReservationId);
        builder.Property(o => o.ReservationExpiresAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.PaymentProvider).HasMaxLength(Order.PaymentProviderMaxLength).IsUnicode(false);
        builder.Property(o => o.PaymentIntentId).HasMaxLength(Order.PaymentIntentIdMaxLength).IsUnicode(false);
        builder.Property(o => o.PaymentFailureReason).HasMaxLength(Order.ReasonMaxLength);
        builder.Property(o => o.CancellationReason).HasMaxLength(Order.ReasonMaxLength);
        builder.Property(o => o.RefundReason).HasMaxLength(Order.ReasonMaxLength);
        builder.Property(o => o.ShippingCarrier).HasMaxLength(Order.ShippingCarrierMaxLength);
        builder.Property(o => o.ShippingTrackingNumber).HasMaxLength(Order.ShippingTrackingNumberMaxLength);

        builder.Property(o => o.CreatedAt).HasConversion(OrderConverters.UtcDateTime).HasPrecision(7).IsRequired();
        builder.Property(o => o.UpdatedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.PaidAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.ProcessingStartedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.ShippedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.DeliveredAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.CancelledAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property(o => o.RefundedAt).HasConversion(OrderConverters.NullableUtcDateTime).HasPrecision(7);
        builder.Property<byte[]>("RowVersion").IsRowVersion().IsRequired();

        builder.HasMany(o => o.Items)
            .WithOne()
            .HasForeignKey(i => i.OrderId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.Navigation(o => o.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(o => o.OrderNumber, "UX_Orders_OrderNumber").IsUnique();
        builder.HasIndex(o => new { o.CustomerId, o.CreatedAt }, "IX_Orders_CustomerId_CreatedAt")
            .IsDescending(false, true);
        builder.HasIndex(o => new { o.Status, o.CreatedAt }, "IX_Orders_Status_CreatedAt")
            .IsDescending(false, true);
        builder.HasIndex(o => o.PaymentIntentId, "IX_Orders_PaymentIntentId")
            .HasFilter("[PaymentIntentId] IS NOT NULL");
        builder.HasIndex(o => o.ReservationId, "IX_Orders_ReservationId")
            .HasFilter("[ReservationId] IS NOT NULL");

        builder.Ignore(o => o.Subtotal);
        builder.Ignore(o => o.DiscountAmount);
        builder.Ignore(o => o.ShippingCost);
        builder.Ignore(o => o.TaxAmount);
        builder.Ignore(o => o.TotalAmount);
        builder.Ignore(o => o.ShippingMethod);
        builder.Ignore(o => o.DomainEvents);
    }
}
