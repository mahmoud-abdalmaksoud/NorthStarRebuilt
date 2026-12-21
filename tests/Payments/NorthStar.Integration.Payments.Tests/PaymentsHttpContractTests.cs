using System.Net;
using System.Text;
using System.Text.Json;
using NorthStar.Api.Payments.Controllers;
using NorthStarRebuilt;
using NorthStarRebuilt.Logging.Security;
using Xunit;

namespace NorthStar.Integration.Payments.Tests;

public sealed class PaymentsHttpContractFixture : IAsyncLifetime
{
    internal PaymentsApiFactory Factory { get; } = new(relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class PaymentsHttpContractTests(PaymentsHttpContractFixture fixture) : IClassFixture<PaymentsHttpContractFixture>
{
    [Theory]
    [InlineData("GET", "/api/payments/orders/11111111-1111-1111-1111-111111111111")]
    [InlineData("POST", "/api/payments/orders/11111111-1111-1111-1111-111111111111/checkout-session")]
    [InlineData("GET", "/api/payments/sessions/cs_test_123")]
    public async Task Protected_payment_endpoints_challenge_unauthenticated_requests(string method, string path)
    {
        using var client = fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await client.SendAsync(request);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "http.401");
        Assert.Contains(response.Headers.WwwAuthenticate, value => value.Scheme == "Bearer");
    }

    [Fact]
    public async Task Stripe_webhook_rejects_missing_or_invalid_signature_with_401_problem_details()
    {
        using var anonymous = fixture.Factory.CreateClient();

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhooks/stripe")
        {
            Content = new StringContent(
                """{"id":"evt_invalid","object":"event","type":"checkout.session.completed","data":{"object":{"id":"cs_1","object":"checkout.session"}}}""",
                Encoding.UTF8, "application/json")
        };
        req.Headers.Add(StripeWebhooksController.StripeSignatureHeaderName, $"t={DateTimeOffset.UtcNow.ToUnixTimeSeconds()},v1=deadbeef");

        using var response = await anonymous.SendAsync(req);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "payments.invalid_webhook_signature");
    }

    [Fact]
    public async Task Stripe_webhook_fails_closed_when_webhook_secret_is_unconfigured()
    {
        await using var factory = new PaymentsApiFactory(environment: "Development", stripeWebhookSecret: null);
        using var anonymous = factory.CreateClient();

        var payload = """{"id":"evt_unconf","object":"event","type":"checkout.session.completed","data":{"object":{"id":"cs_1","object":"checkout.session"}}}""";
        var signature = PaymentsApiFactory.ComputeStripeSignature(payload, PaymentsApiFactory.DefaultTestWebhookSecret);

        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/webhooks/stripe")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        req.Headers.Add(StripeWebhooksController.StripeSignatureHeaderName, signature);

        using var response = await anonymous.SendAsync(req);
        await AssertProblem(response, HttpStatusCode.Unauthorized, "payments.invalid_webhook_signature");
    }

    [Fact]
    public async Task Payments_initialization_is_development_only()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--initialize-payments"
        ]));
        Assert.Contains("only available in Development", exception.Message);
    }

    [Fact]
    public async Task Payment_routes_are_documented_in_openapi_with_expected_security()
    {
        await using var factory = new PaymentsApiFactory(environment: "Development");
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var routes = document.RootElement.GetProperty("paths");

        foreach (var (route, method) in new[]
        {
            ("/api/payments/orders/{orderId}", "get"),
            ("/api/payments/orders/{orderId}/checkout-session", "post"),
            ("/api/payments/sessions/{sessionId}", "get")
        })
        {
            var operation = routes.GetProperty(route).GetProperty(method);
            var requirement = Assert.Single(operation.GetProperty("security").EnumerateArray());
            Assert.True(requirement.TryGetProperty("Bearer", out _));
        }

        Assert.True(routes.TryGetProperty("/api/payments/webhooks/stripe", out _));
    }

    [Fact]
    public void SensitiveDataMasker_redacts_stripe_keys_webhook_secrets_and_signature_headers()
    {
        Assert.True(SensitiveDataMasker.IsSensitiveKey("Stripe-Signature"));

        var scrubbed = SensitiveDataMasker.ScrubText(
            "Failed call with key rk_test_51AbcDefGhIjKlMnOpQrStUv and secret whsec_1234567890abcdef and sk_live_9876543210fedcba");
        Assert.DoesNotContain("rk_test_", scrubbed);
        Assert.DoesNotContain("whsec_", scrubbed);
        Assert.DoesNotContain("sk_live_", scrubbed);
        Assert.Contains(SensitiveDataMasker.RedactedValue, scrubbed);
    }

    internal static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = doc.RootElement.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Contains(errors, err => err.GetProperty("code").GetString() == code);
    }
}
