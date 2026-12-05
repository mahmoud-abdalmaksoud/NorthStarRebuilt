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
using NorthStar.Application.Payments;
using NorthStar.Application.Payments.Abstractions;
using NorthStar.Infrastructure.Payments.Stripe;
using NorthStarRebuilt;

namespace NorthStar.Integration.Payments.Tests;

internal sealed class PaymentsApiFactory(
    string connectionString = "Server=unused;Database=PaymentsContractTests;Integrated Security=True;TrustServerCertificate=True",
    string environment = "Production",
    string? stripeWebhookSecret = PaymentsApiFactory.DefaultTestWebhookSecret,
    bool useStubbedOutboundStripeCalls = true) : WebApplicationFactory<Program>
{
    internal const string DefaultTestWebhookSecret = "whsec_test_integration_signing_secret_987654";
    internal const string JwtIssuer = "NorthStar.Test.Api";
    internal const string JwtAudience = "NorthStar.Test.Client";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    internal StubbedOutboundStripeGateway? StubGateway { get; private set; }

    internal HttpClient CreateAdminClient() => CreateRoleClient("payments-test-admin", AuthRoles.Admin);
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
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["ConnectionStrings:Catalog"] = connectionString,
                [HostDefaults.EnvironmentKey] = environment,
                ["Payments:Provider"] = PaymentsOptions.StripeProvider,
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["Payments:Stripe:WebhookSecret"] = stripeWebhookSecret
            }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:SecretKey"] = JwtSecretKey,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["Payments:Provider"] = PaymentsOptions.StripeProvider,
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["Payments:Stripe:WebhookSecret"] = stripeWebhookSecret
            }));

        if (useStubbedOutboundStripeCalls)
        {
            builder.ConfigureServices(services =>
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
            });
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
