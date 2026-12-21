namespace NorthStar.Application.Inventory;

public sealed class InventoryOptions
{
    public const string SectionName = "Inventory";
    public const int DefaultLowStockThresholdValue = 10;
    public const int DefaultReservationTtlMinutesValue = 15;
    public const int DefaultMaxConcurrencyRetriesValue = 3;
    public const int DefaultExpirationSweepIntervalSecondsValue = 60;
    public const int DefaultOutboxPollIntervalSecondsValue = 10;
    public const int DefaultOutboxMaxRetryAttemptsValue = 5;

    public int DefaultLowStockThreshold { get; init; } = DefaultLowStockThresholdValue;
    public int DefaultReservationTtlMinutes { get; init; } = DefaultReservationTtlMinutesValue;
    public int MaxConcurrencyRetries { get; init; } = DefaultMaxConcurrencyRetriesValue;
    public int ExpirationSweepIntervalSeconds { get; init; } = DefaultExpirationSweepIntervalSecondsValue;
    public int OutboxPollIntervalSeconds { get; init; } = DefaultOutboxPollIntervalSecondsValue;
    public int OutboxMaxRetryAttempts { get; init; } = DefaultOutboxMaxRetryAttemptsValue;
    public bool EnableBackgroundWorkers { get; init; } = true;
    public bool UseAuthoritativeCatalogAvailability { get; init; } = false;

    public bool IsValid() =>
        DefaultLowStockThreshold >= 0 &&
        DefaultReservationTtlMinutes is >= 1 and <= 1440 &&
        MaxConcurrencyRetries is >= 1 and <= 10 &&
        ExpirationSweepIntervalSeconds >= 5 &&
        OutboxPollIntervalSeconds >= 1 &&
        OutboxMaxRetryAttempts >= 1;
}
