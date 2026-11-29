namespace NorthStar.Infrastructure.Orders.Payments;

public sealed class PaymentGatewayOptions
{
    public const string SectionName = "Orders:Payment";
    public const string DefaultDevWebhookSecret = "northstar-dev-payment-webhook-secret-change-in-production";

    /// <summary>
    /// Shared HMAC secret for payment provider webhooks. Defaults to null (fail-closed) so
    /// non-Development environments can never accept webhooks signed with a public development secret.
    /// </summary>
    public string? WebhookSecret { get; init; }
    public int WebhookToleranceSeconds { get; init; } = 300;
}
