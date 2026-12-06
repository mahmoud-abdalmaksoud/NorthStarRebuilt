namespace NorthStar.Infrastructure.Payments.Stripe;

public sealed class StripeOptions
{
    public const string SectionName = "Payments:Stripe";
    public const string DefaultIntegrationIdentifier = "northstar-checkout-k8m2p9vx";
    public const int MinCheckoutSessionExpirationMinutes = 30;
    public const int MaxCheckoutSessionExpirationMinutes = 1440;

    /// <summary>
    /// Stripe Restricted API Key (rk_test_... / rk_live_...) or Secret Key (sk_test_...).
    /// Store strictly in ASP.NET Core User Secrets locally or a secrets vault / environment variables in deployment.
    /// </summary>
    public string? ApiKey { get; init; }

    /// <summary>
    /// Stripe webhook signing secret (whsec_...). Fail-closed when missing.
    /// </summary>
    public string? WebhookSecret { get; init; }

    /// <summary>
    /// Frontend URL Stripe redirects customers to after completing Checkout.
    /// Supports Stripe's {CHECKOUT_SESSION_ID} placeholder and optional {ORDER_ID} placeholder.
    /// </summary>
    public string SuccessUrl { get; init; } = "https://localhost:5001/checkout/success?session_id={CHECKOUT_SESSION_ID}&order_id={ORDER_ID}";

    /// <summary>
    /// Frontend URL Stripe redirects customers to if they cancel on the hosted Checkout page.
    /// Supports optional {ORDER_ID} placeholder.
    /// </summary>
    public string CancelUrl { get; init; } = "https://localhost:5001/checkout/cancel?order_id={ORDER_ID}";

    /// <summary>
    /// Checkout Session expiration in minutes. Stripe strictly requires 30..1440 minutes.
    /// </summary>
    public int CheckoutSessionExpirationMinutes { get; init; } = MinCheckoutSessionExpirationMinutes;

    /// <summary>
    /// Allowed webhook signature timestamp skew in seconds (Stripe default is 300s).
    /// </summary>
    public int WebhookToleranceSeconds { get; init; } = 300;

    /// <summary>
    /// Custom label with 8-letter random suffix for tracking Checkout Sessions in Stripe Dashboard.
    /// </summary>
    public string IntegrationIdentifier { get; init; } = DefaultIntegrationIdentifier;

    public bool HasApiKey => !string.IsNullOrWhiteSpace(ApiKey);
    public bool HasWebhookSecret => !string.IsNullOrWhiteSpace(WebhookSecret);

    public bool HasValidProductionReturnUrls() =>
        IsValidProductionHttpsUrl(SuccessUrl) && IsValidProductionHttpsUrl(CancelUrl);

    private static bool IsValidProductionHttpsUrl(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return false;
        var candidate = template
            .Replace("{CHECKOUT_SESSION_ID}", "cs_test_placeholder", StringComparison.OrdinalIgnoreCase)
            .Replace("{ORDER_ID}", Guid.Empty.ToString("D"), StringComparison.OrdinalIgnoreCase);

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
            return false;

        return string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
               !uri.IsLoopback &&
               !string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }
}
