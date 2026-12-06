namespace NorthStar.Api.Common;

public static class AuthPolicies
{
    public const string Admin = "AdminOnly";
    public const string AdminRole = "Admin";
    public const string SubjectClaim = "sub";
    public const string CredentialRateLimit = "CredentialRequests";
    public const string CheckoutRateLimit = "CheckoutAndPayments";
    public const string CatalogSearchRateLimit = "CatalogSearch";
    public const string WebhookRateLimit = "PaymentWebhooks";
    public const string HealthProbeRateLimit = "HealthProbes";
    public const string OAuthClient = "OAuthClient";
    public const string SpaClient = "SpaClient";
}
