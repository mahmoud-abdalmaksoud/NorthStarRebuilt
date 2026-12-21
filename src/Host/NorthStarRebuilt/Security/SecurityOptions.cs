namespace NorthStarRebuilt.Security;

public sealed class SecurityOptions
{
    public const string SectionName = "Security";

    /// <summary>
    /// When true in non-Development environments, startup fails closed on insecure production settings
    /// (e.g., AllowedHosts="*", Payments:Provider="Simulated", SQL TrustServerCertificate=True, or missing Stripe prod config).
    /// Always enable in real production deployments.
    /// </summary>
    public bool StrictProductionChecks { get; init; }

    public SecurityHeadersOptions Headers { get; init; } = new();
    public ReverseProxyOptions ReverseProxy { get; init; } = new();
    public CorsSecurityOptions Cors { get; init; } = new();
    public RequestLimitsOptions RequestLimits { get; init; } = new();
    public RateLimitingSecurityOptions RateLimiting { get; init; } = new();
    public HttpsSecurityOptions Https { get; init; } = new();
}

public sealed class SecurityHeadersOptions
{
    public bool Enabled { get; init; } = true;
    public bool DefaultNoStoreCacheControl { get; init; } = true;
    public string ContentSecurityPolicy { get; init; } = "default-src 'none'; frame-ancestors 'none'";
    public string PermissionsPolicy { get; init; } =
        "accelerometer=(), camera=(), geolocation=(), gyroscope=(), magnetometer=(), microphone=(), payment=(), usb=()";
    public string ReferrerPolicy { get; init; } = "no-referrer";
}

public sealed class ReverseProxyOptions
{
    public bool Enabled { get; init; } = true;
    public int ForwardLimit { get; init; } = 1;
    public string[] KnownProxies { get; init; } = [];
    public string[] KnownNetworks { get; init; } = [];
}

public sealed class CorsSecurityOptions
{
    public string[] AllowedOrigins { get; init; } = [];
    public bool AllowCredentials { get; init; }
    public int PreflightMaxAgeSeconds { get; init; } = 600;
}

public sealed class RequestLimitsOptions
{
    public long MaxRequestBodySizeBytes { get; init; } = 1_048_576; // 1 MB default for JSON API
    public int RequestHeadersTimeoutSeconds { get; init; } = 15;
    public int DefaultRequestTimeoutSeconds { get; init; } = 20;
    public int AuthRequestTimeoutSeconds { get; init; } = 10;
    public int WebhookRequestTimeoutSeconds { get; init; } = 15;
    public int JsonMaxDepth { get; init; } = 32;
}

public sealed class RateLimitingSecurityOptions
{
    public int GlobalConcurrencyLimit { get; init; } = 200;
    public int GlobalAuthenticatedPermitsPerMinute { get; init; } = 240;
    public int GlobalAnonymousPermitsPerMinute { get; init; } = 120;
    public int CredentialPermitsPerMinute { get; init; } = 30;
    public int CredentialSegmentsPerWindow { get; init; } = 3;
    public int CheckoutPermitsPerMinute { get; init; } = 20;
    public int CatalogSearchPermitsPerMinute { get; init; } = 120;
    public int WebhookPermitsPerMinute { get; init; } = 300;
    public int HealthProbePermitsPerMinute { get; init; } = 60;
}

public sealed class HttpsSecurityOptions
{
    public bool EnableHsts { get; init; } = true;
    public int HstsMaxAgeDays { get; init; } = 365;
    public bool HstsIncludeSubDomains { get; init; } = true;
    public bool EnableHttpsRedirection { get; init; } = true;
    public int? HttpsPort { get; init; }
}
