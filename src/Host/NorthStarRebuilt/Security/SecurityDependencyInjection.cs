using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using NorthStar.Api.Common;
using NorthStar.Application.Payments;
using NorthStar.Infrastructure.Payments.Stripe;

namespace NorthStarRebuilt.Security;

internal static class SecurityDependencyInjection
{
    internal static void ConfigureKestrelSecurity(this ConfigureWebHostBuilder webHost, IConfiguration configuration)
    {
        var limits = configuration.GetSection($"{SecurityOptions.SectionName}:RequestLimits").Get<RequestLimitsOptions>()
            ?? new RequestLimitsOptions();

        webHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = Math.Clamp(limits.MaxRequestBodySizeBytes, 8 * 1024, 30 * 1024 * 1024);
            kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(Math.Clamp(limits.RequestHeadersTimeoutSeconds, 5, 120));
        });
    }

    internal static IServiceCollection AddApiSecurity(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        var security = configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>()
            ?? new SecurityOptions();

        services.AddOptions<SecurityOptions>()
            .Bind(configuration.GetSection(SecurityOptions.SectionName))
            .Validate(o => o.RequestLimits.MaxRequestBodySizeBytes >= 8 * 1024, "Security:RequestLimits:MaxRequestBodySizeBytes must be >= 8192.")
            .Validate(o => o.RequestLimits.JsonMaxDepth is >= 8 and <= 64, "Security:RequestLimits:JsonMaxDepth must be between 8 and 64.")
            .Validate(o => o.RateLimiting.GlobalConcurrencyLimit >= 1, "Security:RateLimiting:GlobalConcurrencyLimit must be >= 1.")
            .Validate(o => o.RateLimiting.CredentialPermitsPerMinute >= 1, "Security:RateLimiting:CredentialPermitsPerMinute must be >= 1.")
            .Validate(o => !o.Cors.AllowCredentials || o.Cors.AllowedOrigins.All(origin => origin != "*"),
                "CORS AllowCredentials cannot be combined with wildcard '*' origin.")
            .ValidateOnStart();

        ConfigureForwardedHeaders(services);
        ConfigureHstsAndHttps(services, security.Https, environment);
        ConfigureCors(services);
        ConfigureRateLimiting(services);
        ConfigureRequestTimeouts(services, security.RequestLimits);

        return services;
    }

    internal static void ValidateProductionSecurityStartup(this WebApplication app, ILogger logger)
    {
        if (app.Environment.IsDevelopment())
            return;

        var configuration = app.Configuration;
        var security = configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>()
            ?? new SecurityOptions();
        var paymentsOptions = configuration.GetSection(PaymentsOptions.SectionName).Get<PaymentsOptions>()
            ?? new PaymentsOptions();
        var stripeOptions = configuration.GetSection(StripeOptions.SectionName).Get<StripeOptions>();
        var connectionString = configuration.GetConnectionString("Catalog");
        var violations = new List<string>();

        var allowedHosts = configuration["AllowedHosts"];
        if (string.IsNullOrWhiteSpace(allowedHosts) || allowedHosts.Trim() == "*")
            violations.Add("AllowedHosts is '*' in a non-Development environment; restrict to explicit production hostnames.");

        if (!paymentsOptions.IsStripeEnabled)
            violations.Add($"Payments:Provider is '{paymentsOptions.Provider}' in a non-Development environment; configure a real payment provider.");
        else if (stripeOptions is null || !stripeOptions.HasApiKey || !stripeOptions.HasWebhookSecret || !stripeOptions.HasValidProductionReturnUrls())
            violations.Add("Payments:Stripe is enabled in a non-Development environment without ApiKey, WebhookSecret, or non-localhost HTTPS SuccessUrl/CancelUrl.");

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                var sqlBuilder = new SqlConnectionStringBuilder(connectionString);
                if (sqlBuilder.Encrypt == SqlConnectionEncryptOption.Optional || sqlBuilder.TrustServerCertificate)
                    violations.Add("SQL Server connection string must enforce Encrypt=True and TrustServerCertificate=False in Production.");
            }
            catch (ArgumentException)
            {
                violations.Add("SQL Server connection string is invalid.");
            }
        }

        if (violations.Count == 0)
            return;

        foreach (var violation in violations)
            logger.LogCritical("Production security configuration violation: {Violation}", violation);

        if (security.StrictProductionChecks)
            throw new InvalidOperationException("Production security startup check failed: " + string.Join(" | ", violations));
    }

    private static void ConfigureForwardedHeaders(IServiceCollection services)
    {
        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IOptions<SecurityOptions>>((options, securityOptions) =>
            {
                var proxy = securityOptions.Value.ReverseProxy;
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();

                foreach (var rawProxy in proxy.KnownProxies)
                {
                    if (IPAddress.TryParse(rawProxy?.Trim(), out var ip))
                        options.KnownProxies.Add(ip);
                }

                // .NET 10+: use KnownIPNetworks (System.Net.IPNetwork); KnownNetworks is obsolete (ASPDEPR005).
                foreach (var rawNetwork in proxy.KnownNetworks)
                {
                    if (!string.IsNullOrWhiteSpace(rawNetwork) && System.Net.IPNetwork.TryParse(rawNetwork.Trim(), out var network))
                        options.KnownIPNetworks.Add(network);
                }

                // Fail closed: only trust X-Forwarded-* headers when at least one proxy/network is explicitly configured.
                var hasTrustedProxy = options.KnownProxies.Count > 0 || options.KnownIPNetworks.Count > 0;
                options.ForwardedHeaders = proxy.Enabled && hasTrustedProxy
                    ? ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
                    : ForwardedHeaders.None;
                options.ForwardLimit = Math.Clamp(proxy.ForwardLimit, 1, 10);
            });
    }

    private static void ConfigureHstsAndHttps(
        IServiceCollection services,
        HttpsSecurityOptions https,
        IHostEnvironment environment)
    {
        if (https.EnableHsts)
        {
            services.AddHsts(options =>
            {
                options.MaxAge = TimeSpan.FromDays(Math.Clamp(https.HstsMaxAgeDays, 1, 730));
                options.IncludeSubDomains = https.HstsIncludeSubDomains;
                options.Preload = false;
            });
        }

        if (!environment.IsDevelopment() && https.EnableHttpsRedirection && https.HttpsPort is > 0 and <= 65535)
        {
            services.AddHttpsRedirection(options => options.HttpsPort = https.HttpsPort);
        }
    }

    private static void ConfigureCors(IServiceCollection services)
    {
        services.AddCors();
        services.AddOptions<CorsOptions>()
            .Configure<IOptions<SecurityOptions>, IConfiguration>((options, securityOptions, configuration) =>
            {
                var cors = securityOptions.Value.Cors;
                var spaOrigins = cors.AllowedOrigins
                    .Where(origin => !string.IsNullOrWhiteSpace(origin) && origin.Trim() != "*")
                    .Select(origin => origin.Trim().TrimEnd('/'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                options.AddPolicy(AuthPolicies.OAuthClient, policy =>
                {
                    var oauthOrigin = configuration["Authentication:Google:ClientOrigin"];
                    if (!string.IsNullOrWhiteSpace(oauthOrigin))
                        policy.WithOrigins(oauthOrigin.Trim().TrimEnd('/'));
                    policy.WithMethods(HttpMethods.Post)
                        .WithHeaders("Content-Type", "X-Requested-With", "X-Auth-Refresh-Transport");
                });

                options.AddPolicy(AuthPolicies.SpaClient, policy =>
                {
                    if (spaOrigins.Length > 0)
                    {
                        policy.WithOrigins(spaOrigins)
                            .WithMethods(HttpMethods.Get, HttpMethods.Post, HttpMethods.Put, HttpMethods.Delete, HttpMethods.Options)
                            .WithHeaders(
                                "Authorization",
                                "Content-Type",
                                "Idempotency-Key",
                                "If-Match",
                                "If-None-Match",
                                "X-Correlation-Id",
                                "X-Requested-With",
                                "X-Auth-Refresh-Transport",
                                "X-XSRF-TOKEN",
                                "X-Background-Poll")
                            .WithExposedHeaders("X-Correlation-Id", "ETag", "Retry-After")
                            .SetPreflightMaxAge(TimeSpan.FromSeconds(Math.Clamp(cors.PreflightMaxAgeSeconds, 0, 86400)));

                        if (cors.AllowCredentials)
                            policy.AllowCredentials();
                    }
                });
            });
    }

    private static void ConfigureRateLimiting(IServiceCollection services)
    {
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<SecurityOptions>>((options, securityOptions) =>
            {
                var limits = securityOptions.Value.RateLimiting;
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Global chained limiter: concurrency cap + authenticated-user / anonymous-IP sliding window.
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(_ =>
                    RateLimitPartition.GetConcurrencyLimiter(
                        "global-concurrency",
                        _ => new ConcurrencyLimiterOptions
                        {
                            PermitLimit = Math.Max(1, limits.GlobalConcurrencyLimit),
                            QueueLimit = 0,
                            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
                        })),
                PartitionedRateLimiter.Create<HttpContext, string>(context =>
                {
                    var subject = GetAuthenticatedSubject(context);
                    if (subject is not null)
                    {
                        return RateLimitPartition.GetSlidingWindowLimiter(
                            "user:" + subject,
                            _ => new SlidingWindowRateLimiterOptions
                            {
                                PermitLimit = Math.Max(1, limits.GlobalAuthenticatedPermitsPerMinute),
                                Window = TimeSpan.FromMinutes(1),
                                SegmentsPerWindow = 4,
                                QueueLimit = 0
                            });
                    }

                    return RateLimitPartition.GetSlidingWindowLimiter(
                        "ip:" + ResolveClientIp(context),
                        _ => new SlidingWindowRateLimiterOptions
                        {
                            PermitLimit = Math.Max(1, limits.GlobalAnonymousPermitsPerMinute),
                            Window = TimeSpan.FromMinutes(1),
                            SegmentsPerWindow = 4,
                            QueueLimit = 0
                        });
                }));

            // Strict Sliding Window on auth credential endpoints (prevents Fixed Window boundary bursts).
            options.AddPolicy(AuthPolicies.CredentialRateLimit, context =>
                RateLimitPartition.GetSlidingWindowLimiter(
                    "cred:" + ResolveClientIp(context),
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, limits.CredentialPermitsPerMinute),
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = Math.Clamp(limits.CredentialSegmentsPerWindow, 1, 12),
                        QueueLimit = 0
                    }));

            // Per-user Token Bucket on Checkout & Stripe Checkout Session initiation (prevents inventory hoarding & Stripe quota abuse).
            options.AddPolicy(AuthPolicies.CheckoutRateLimit, context =>
                RateLimitPartition.GetTokenBucketLimiter(
                    "checkout:" + (GetAuthenticatedSubject(context) ?? ResolveClientIp(context)),
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = Math.Max(1, limits.CheckoutPermitsPerMinute),
                        TokensPerPeriod = Math.Max(1, limits.CheckoutPermitsPerMinute),
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

            // Sliding Window on public catalog search and inventory availability (mitigates wildcard SQL CPU abuse & scraping).
            options.AddPolicy(AuthPolicies.CatalogSearchRateLimit, context =>
                RateLimitPartition.GetSlidingWindowLimiter(
                    "catalog:" + ResolveClientIp(context),
                    _ => new SlidingWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, limits.CatalogSearchPermitsPerMinute),
                        Window = TimeSpan.FromMinutes(1),
                        SegmentsPerWindow = 4,
                        QueueLimit = 0
                    }));

            // High-burst Token Bucket for signed provider webhooks so flash-sale bursts are never dropped.
            options.AddPolicy(AuthPolicies.WebhookRateLimit, context =>
                RateLimitPartition.GetTokenBucketLimiter(
                    "webhook:" + ResolveClientIp(context),
                    _ => new TokenBucketRateLimiterOptions
                    {
                        TokenLimit = Math.Max(1, limits.WebhookPermitsPerMinute),
                        TokensPerPeriod = Math.Max(1, limits.WebhookPermitsPerMinute),
                        ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

            // Bounded rate limit for anonymous health endpoints.
            options.AddPolicy(AuthPolicies.HealthProbeRateLimit, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    "health:" + ResolveClientIp(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = Math.Max(1, limits.HealthProbePermitsPerMinute),
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0
                    }));

            options.OnRejected = (context, _) =>
            {
                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : 60;
                context.HttpContext.Response.Headers.RetryAfter =
                    retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                var logger = context.HttpContext.RequestServices
                    .GetService<ILoggerFactory>()?.CreateLogger("NorthStarRebuilt.Security.RateLimiting");
                logger?.LogWarning(
                    "Rate limit rejected request for {RequestMethod} {RequestPath}. ClientIP={ClientIP}",
                    context.HttpContext.Request.Method,
                    context.HttpContext.Request.Path.Value,
                    ResolveClientIp(context.HttpContext));

                return ValueTask.CompletedTask;
            };
        });
    }

    private static void ConfigureRequestTimeouts(IServiceCollection services, RequestLimitsOptions limits)
    {
        services.AddRequestTimeouts(options =>
        {
            options.DefaultPolicy = new Microsoft.AspNetCore.Http.Timeouts.RequestTimeoutPolicy
            {
                Timeout = TimeSpan.FromSeconds(Math.Clamp(limits.DefaultRequestTimeoutSeconds, 1, 300)),
                TimeoutStatusCode = StatusCodes.Status504GatewayTimeout
            };
            options.AddPolicy("AuthTimeout", TimeSpan.FromSeconds(Math.Clamp(limits.AuthRequestTimeoutSeconds, 1, 120)));
            options.AddPolicy("WebhookTimeout", TimeSpan.FromSeconds(Math.Clamp(limits.WebhookRequestTimeoutSeconds, 1, 120)));
        });
    }

    private static string? GetAuthenticatedSubject(HttpContext context) =>
        context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirstValue(AuthPolicies.SubjectClaim)
            : null;

    private static string ResolveClientIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown";
}
