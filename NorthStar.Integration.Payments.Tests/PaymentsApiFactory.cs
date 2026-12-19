using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Infrastructure.Payments.Stripe;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt;

namespace NorthStar.Integration.Payments.Tests;

internal sealed class PaymentsApiFactory(
    string connectionString = "Server=unused;Database=PaymentsContractTests;Integrated Security=True;TrustServerCertificate=True",
    string environment = "Production",
    string? stripeWebhookSecret = PaymentsApiFactory.DefaultTestWebhookSecret,
    bool useStubbedOutboundStripeCalls = true,
    bool relaxRateLimiting = false) : WebApplicationFactory<Program>
{
    internal const string DefaultTestWebhookSecret = "whsec_test_integration_signing_secret_987654";
    internal const string JwtIssuer = "NorthStar.Test.Api";
    internal const string JwtAudience = "NorthStar.Test.Client";
    internal const string StaffJwtAudience = "NorthStar.Test.Admin";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly ConcurrentDictionary<Guid, StaffSessionValidationResult> _activeStaffSessions = new();

    internal StubbedOutboundStripeGateway? StubGateway { get; private set; }

    internal HttpClient CreateAdminClient(params string[] roles)
    {
        var client = CreateClient();
        var staffIssuer = Services.GetRequiredService<IStaffAccessTokenIssuer>();
        var effectiveRoles = roles.Length == 0 ? [StaffRoles.SuperAdmin] : roles;
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        _activeStaffSessions[sessionId] = new StaffSessionValidationResult(
            true, Guid.NewGuid(), "payments-test-admin", "Payments Admin", sessionId, 1, now, effectiveRoles,
            StaffRolePermissions.ResolvePermissions(effectiveRoles));
        var (token, _) = staffIssuer.Issue("payments-test-admin", "payments-test-admin@example.test", "Payments Admin", sessionId, 1, now, effectiveRoles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    internal HttpClient CreateCustomerClient(string userId) => CreateRoleClient(userId, AuthRoles.Customer);

    private HttpClient CreateRoleClient(string userId, string role)
    {
        var client = CreateClient();
        var issuer = Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue(userId, $"{userId}@example.test", [role]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    internal static string ComputeStripeSignature(string rawPayload, string secret, long? unixTimestamp = null)
    {
        var ts = unixTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signedPayload = $"{ts}.{rawPayload}";
        var mac = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(signedPayload));
        return $"t={ts},v1={Convert.ToHexString(mac).ToLowerInvariant()}";
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        SqlServerTestDatabase.EnsureHeavyProcessSlot();

        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Catalog"] = connectionString,
                ["ConnectionStrings:Redis"] = "",
                ["Caching:Redis:Enabled"] = "false",
                ["Elasticsearch:Enabled"] = "false",
                ["Elasticsearch:AutoIndexOnStartup"] = "false",
                ["SemanticSearch:Enabled"] = "false",
                ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
                [HostDefaults.EnvironmentKey] = environment,
                ["Payments:Provider"] = PaymentsOptions.StripeProvider,
                ["DatabaseLogging:Enabled"] = "false",
                ["LogRetention:Enabled"] = "false",
                ["Audit:EnableRetentionWorker"] = "false",
                ["Auth:EnforceLiveCustomerSuspension"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false",
                ["Payments:Stripe:WebhookSecret"] = stripeWebhookSecret
            }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = "",
                ["Caching:Redis:Enabled"] = "false",
                ["Elasticsearch:Enabled"] = "false",
                ["Elasticsearch:AutoIndexOnStartup"] = "false",
                ["SemanticSearch:Enabled"] = "false",
                ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
                ["Serilog:MinimumLevel:Default"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStar"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStar.Infrastructure.Caching"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStarRebuilt"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.Hosting.Lifetime"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore.ResponseCaching.ResponseCachingMiddleware"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.Extensions.Caching.Hybrid"] = "Warning",
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:SecretKey"] = JwtSecretKey,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["StaffJwt:Audience"] = StaffJwtAudience,
                ["Payments:Provider"] = PaymentsOptions.StripeProvider,
                ["DatabaseLogging:Enabled"] = "false",
                ["LogRetention:Enabled"] = "false",
                ["Audit:EnableRetentionWorker"] = "false",
                ["Auth:EnforceLiveCustomerSuspension"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false",
                ["Payments:Stripe:WebhookSecret"] = stripeWebhookSecret
            };
            if (relaxRateLimiting)
            {
                settings["Security:RateLimiting:GlobalAuthenticatedPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:GlobalAnonymousPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CredentialPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CheckoutPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CatalogSearchPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:WebhookPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:HealthProbePermitsPerMinute"] = "10000";
            }
            configuration.AddInMemoryCollection(settings);
        });

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStaffSessionValidator>();
            services.AddScoped<IStaffSessionValidator>(_ => new StubStaffSessionValidator(_activeStaffSessions));
            services.RemoveAll<IAuditWriter>();
            services.AddScoped<IAuditWriter>(_ => NullAuditWriter.Instance);

            if (useStubbedOutboundStripeCalls)
            {
                services.RemoveAll<IPaymentGateway>();
                services.AddSingleton<IPaymentGateway>(sp =>
                {
                    var realGateway = new StripePaymentGateway(
                        sp.GetRequiredService<StripeOptions>(),
                        sp.GetRequiredService<TimeProvider>());
                    StubGateway = new StubbedOutboundStripeGateway(realGateway, sp.GetRequiredService<TimeProvider>());
                    return StubGateway;
                });
            }
        });
    }

    private sealed class StubStaffSessionValidator(
        ConcurrentDictionary<Guid, StaffSessionValidationResult> sessions) : IStaffSessionValidator
    {
        public Task<StaffSessionValidationResult> ValidateAsync(
            string userId,
            Guid sessionId,
            int permissionVersion,
            bool isBackgroundPoll,
            CancellationToken cancellationToken = default)
        {
            if (sessions.TryGetValue(sessionId, out var found) &&
                string.Equals(found.UserId, userId, StringComparison.Ordinal) &&
                found.PermissionVersion == permissionVersion)
            {
                return Task.FromResult(found);
            }

            return Task.FromResult(new StaffSessionValidationResult(
                false, Guid.Empty, string.Empty, string.Empty, Guid.Empty, 0, DateTimeOffset.MinValue, [], [], "Session not active."));
        }
    }
}

/// <summary>
/// Application integration test double that stubs outbound Stripe HTTP calls (no live internet traffic)
/// while delegating webhook cryptographic verification and event parsing directly to the real StripePaymentGateway
/// (Stripe.net EventUtility.ConstructEvent).
/// </summary>
internal sealed class StubbedOutboundStripeGateway(
    StripePaymentGateway realStripeGateway,
    TimeProvider timeProvider) : IPaymentGateway
{
    public string ProviderName => realStripeGateway.ProviderName;
    public int CreateSessionCalls { get; private set; }
    public int ExpireSessionCalls { get; private set; }
    public int RefundCalls { get; private set; }

    public void ResetCounters()
    {
        CreateSessionCalls = 0;
        ExpireSessionCalls = 0;
        RefundCalls = 0;
    }

    public Task<Result<CheckoutSessionResult>> CreateCheckoutSessionAsync(
        CreateCheckoutSessionRequest request, CancellationToken cancellationToken)
    {
        CreateSessionCalls++;
        var sessionId = $"cs_test_{request.PaymentId:N}"[..28];
        return Task.FromResult(Result<CheckoutSessionResult>.Success(new CheckoutSessionResult(
            ProviderName,
            sessionId,
            $"https://checkout.stripe.com/c/pay/{sessionId}",
            null,
            "open",
            timeProvider.GetUtcNow().UtcDateTime.AddMinutes(30))));
    }

    public Task<Result<bool>> ExpireCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken)
    {
        ExpireSessionCalls++;
        return Task.FromResult(Result<bool>.Success(true));
    }

    public Task<Result<GatewayRefundResult>> RefundPaymentAsync(
        GatewayRefundRequest request, CancellationToken cancellationToken)
    {
        RefundCalls++;
        return Task.FromResult(Result<GatewayRefundResult>.Success(
            new GatewayRefundResult(ProviderName, $"re_test_{request.PaymentId:N}"[..24], "succeeded")));
    }

    public Result<VerifiedWebhookEvent> VerifyAndParseWebhook(string rawPayload, string? signatureHeader) =>
        realStripeGateway.VerifyAndParseWebhook(rawPayload, signatureHeader);
}
