using System.Net;
using System.Net.Http.Json;

namespace NorthStar.Security.Tests;

public sealed class RateLimitingAndForwardedHeadersTests
{
    [Fact]
    public async Task Login_endpoint_enforces_sliding_window_rate_limit_with_retry_after()
    {
        await using var factory = new SecurityTestApiFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Security:RateLimiting:CredentialPermitsPerMinute"] = "3",
            ["Security:RateLimiting:CredentialSegmentsPerWindow"] = "3"
        });
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var attempt = await client.PostAsJsonAsync("/api/auth/login", new { email = "bad", password = "" });
            Assert.Equal(HttpStatusCode.BadRequest, attempt.StatusCode);
        }

        using var throttled = await client.PostAsJsonAsync("/api/auth/login", new { email = "bad", password = "" });
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotNull(throttled.Headers.RetryAfter);
    }

    [Fact]
    public async Task Untrusted_x_forwarded_for_header_cannot_bypass_rate_limiting()
    {
        await using var factory = new SecurityTestApiFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Security:RateLimiting:CredentialPermitsPerMinute"] = "2",
            ["Security:RateLimiting:CredentialSegmentsPerWindow"] = "2"
        });
        using var client = factory.CreateClient();

        for (var i = 0; i < 2; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
            {
                Content = JsonContent.Create(new { email = "bad", password = "" })
            };
            // Attacker rotates spoofed X-Forwarded-For on every request; proxy is NOT trusted, so it must be ignored!
            req.Headers.Add("X-Forwarded-For", $"203.0.113.{i + 10}");
            using var res = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        using var spoofedThird = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "bad", password = "" })
        };
        spoofedThird.Headers.Add("X-Forwarded-For", "198.51.100.99");
        using var throttled = await client.SendAsync(spoofedThird);

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
    }

    [Fact]
    public async Task Checkout_payment_endpoint_has_dedicated_per_user_rate_limit()
    {
        await using var factory = new SecurityTestApiFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Security:RateLimiting:CheckoutPermitsPerMinute"] = "2"
        });
        using var customer = factory.CreateAuthenticatedClient("checkout-abuser");

        for (var i = 0; i < 2; i++)
        {
            using var res = await customer.PostAsync($"/api/payments/orders/{Guid.Empty}/checkout-session", content: null);
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        }

        using var throttled = await customer.PostAsync($"/api/payments/orders/{Guid.Empty}/checkout-session", content: null);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.NotNull(throttled.Headers.RetryAfter);
    }
}
