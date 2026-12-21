using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Application.Orders;

public sealed class ShippingMethodOption
{
    public string Code { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public decimal Cost { get; init; }
    public decimal? FreeOverSubtotal { get; init; }
    public bool IsActive { get; init; } = true;
}

public enum CouponDiscountType
{
    Percentage = 1,
    FixedAmount = 2
}

public sealed class CouponOption
{
    public string Code { get; init; } = string.Empty;
    public CouponDiscountType DiscountType { get; init; } = CouponDiscountType.Percentage;
    public decimal Value { get; init; }
    public decimal? MinimumSubtotal { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public bool IsActive { get; init; } = true;
}

public sealed class OrdersOptions
{
    public const string SectionName = "Orders";
    public const string DefaultCurrencyCode = "USD";
    public const int DefaultReservationTtlMinutesValue = 15;
    public const int DefaultMaxConcurrencyRetriesValue = 3;
    public const int DefaultIdempotencyRetentionHoursValue = 24;
    public const int DefaultIdempotencyLeaseTimeoutMinutesValue = 5;
    public const int DefaultOutboxPollIntervalSecondsValue = 10;
    public const int DefaultOutboxMaxRetryAttemptsValue = 5;

    public string Currency { get; init; } = DefaultCurrencyCode;
    public decimal DefaultTaxRate { get; init; } = 0.08m;
    public int ReservationTtlMinutes { get; init; } = DefaultReservationTtlMinutesValue;
    public int MaxConcurrencyRetries { get; init; } = DefaultMaxConcurrencyRetriesValue;
    public int IdempotencyRetentionHours { get; init; } = DefaultIdempotencyRetentionHoursValue;
    public int IdempotencyLeaseTimeoutMinutes { get; init; } = DefaultIdempotencyLeaseTimeoutMinutesValue;
    public int OutboxPollIntervalSeconds { get; init; } = DefaultOutboxPollIntervalSecondsValue;
    public int OutboxMaxRetryAttempts { get; init; } = DefaultOutboxMaxRetryAttemptsValue;
    public bool EnableBackgroundWorkers { get; init; } = true;
    public int PaidOverdueHours { get; init; } = 24;
    public int ProcessingOverdueHours { get; init; } = 48;
    public int ShippedOverdueDays { get; init; } = 7;

    public List<ShippingMethodOption> ShippingMethods { get; init; } =
    [
        new() { Code = "standard", DisplayName = "Standard Shipping (5-7 Business Days)", Cost = 9.99m, FreeOverSubtotal = 100.00m, IsActive = true },
        new() { Code = "express", DisplayName = "Express Shipping (2-3 Business Days)", Cost = 24.99m, FreeOverSubtotal = null, IsActive = true }
    ];

    public List<CouponOption> Coupons { get; init; } =
    [
        new() { Code = "WELCOME10", DiscountType = CouponDiscountType.Percentage, Value = 10m, MinimumSubtotal = 50m, IsActive = true },
        new() { Code = "SAVE20", DiscountType = CouponDiscountType.FixedAmount, Value = 20m, MinimumSubtotal = 100m, IsActive = true }
    ];

    public bool IsValid()
    {
        try
        {
            Domain.Orders.ValueObjects.Currency.From(Currency);
        }
        catch
        {
            return false;
        }

        return DefaultTaxRate is >= 0m and <= 1m &&
               ReservationTtlMinutes is >= 1 and <= 1440 &&
               MaxConcurrencyRetries is >= 1 and <= 10 &&
               IdempotencyRetentionHours >= 1 &&
               IdempotencyLeaseTimeoutMinutes is >= 1 and <= 60 &&
               OutboxPollIntervalSeconds >= 1 &&
               OutboxMaxRetryAttempts >= 1 &&
               PaidOverdueHours >= 1 &&
               ProcessingOverdueHours >= 1 &&
               ShippedOverdueDays >= 1 &&
               ShippingMethods is not null &&
               ShippingMethods.All(m => !string.IsNullOrWhiteSpace(m.Code) && !string.IsNullOrWhiteSpace(m.DisplayName) && m.Cost >= 0m);
    }
}
