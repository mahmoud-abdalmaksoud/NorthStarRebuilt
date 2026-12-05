namespace NorthStar.Application.Payments;

public sealed class PaymentsOptions
{
    public const string SectionName = "Payments";
    public const string SimulatedProvider = "Simulated";
    public const string StripeProvider = "Stripe";

    public string Provider { get; init; } = SimulatedProvider;
    public int MaxConcurrencyRetries { get; init; } = 3;
    public int OutboxPollIntervalSeconds { get; init; } = 10;
    public int OutboxMaxRetryAttempts { get; init; } = 5;
    public bool EnableBackgroundWorkers { get; init; } = true;

    public bool IsStripeEnabled =>
        string.Equals(Provider?.Trim(), StripeProvider, StringComparison.OrdinalIgnoreCase);

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Provider) &&
        MaxConcurrencyRetries is >= 1 and <= 10 &&
        OutboxPollIntervalSeconds >= 1 &&
        OutboxMaxRetryAttempts >= 1;
}
