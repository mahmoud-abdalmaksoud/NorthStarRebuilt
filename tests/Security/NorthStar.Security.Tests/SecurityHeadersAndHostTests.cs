using System.Net;
using System.Text;
using System.Text.Json;

namespace NorthStar.Security.Tests;

[Collection(DefaultSecurityApiCollection.Name)]
public sealed class SecurityHeadersAndHostTests(DefaultSecurityApiFixture shared)
{
    [Fact]
    public async Task Api_responses_include_hardened_security_headers_and_default_no_store()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("nosniff", Assert.Single(response.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal("DENY", Assert.Single(response.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("no-referrer", Assert.Single(response.Headers.GetValues("Referrer-Policy")));
        Assert.Contains("default-src 'none'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        Assert.Contains("camera=()", Assert.Single(response.Headers.GetValues("Permissions-Policy")));
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.False(response.Headers.Contains("X-Powered-By"));
        Assert.False(response.Headers.Contains("Server"));
    }

    [Fact]
    public async Task Oversized_request_body_exceeding_global_limit_is_rejected_with_413()
    {
        await using var factory = new SecurityTestApiFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Security:RequestLimits:MaxRequestBodySizeBytes"] = "16384"
        });
        using var client = factory.CreateClient();

        var hugePayload = "{\"email\":\"a@b.com\",\"password\":\"" + new string('A', 20_000) + "\"}";
        using var content = new StringContent(hugePayload, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/auth/login", content);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Deeply_nested_json_payload_exceeding_max_depth_is_rejected_with_400()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        var nested = new string('[', 45) + "1" + new string(']', 45);
        var payload = "{\"email\":\"a@b.com\",\"extra\":" + nested + "}";
        using var content = new StringContent(payload, Encoding.UTF8, "application/json");
        using var response = await client.PostAsync("/api/auth/login", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public void StrictProductionChecks_fails_closed_when_insecure_production_settings_exist()
    {
        var factory = new SecurityTestApiFactory(
            environment: "Production",
            extraConfig: new Dictionary<string, string?>
            {
                ["Security:StrictProductionChecks"] = "true",
                ["AllowedHosts"] = "*",
                ["Payments:Provider"] = "Simulated"
            });

        var exception = Assert.Throws<InvalidOperationException>(() => _ = factory.CreateClient());
        Assert.Contains("Production security startup check failed", exception.Message);
        Assert.Contains("AllowedHosts", exception.Message);
        Assert.Contains("Payments:Provider", exception.Message);
    }

    [Fact]
    public async Task Version_endpoint_returns_ok_with_build_metadata()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var body = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("version").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("commit").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("environment").GetString()));
        Assert.Equal("ok", root.GetProperty("status").GetString());
    }
}
