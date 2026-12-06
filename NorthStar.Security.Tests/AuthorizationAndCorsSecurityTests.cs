using System.Net;
using NorthStar.Application.Auth;

namespace NorthStar.Security.Tests;

public sealed class AuthorizationAndCorsSecurityTests
{
    [Theory]
    [InlineData("GET", "/api/auth/me")]
    [InlineData("POST", "/api/auth/logout-all")]
    [InlineData("GET", "/api/orders")]
    [InlineData("GET", "/api/cart")]
    [InlineData("GET", "/api/wishlist")]
    [InlineData("GET", "/api/admin/orders")]
    [InlineData("GET", "/api/inventory")]
    [InlineData("GET", "/api/warehouses")]
    [InlineData("GET", "/api/catalog/admin/products")]
    public async Task Anonymous_caller_cannot_access_protected_endpoints(string method, string path)
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("GET", "/api/admin/orders")]
    [InlineData("GET", "/api/inventory")]
    [InlineData("GET", "/api/warehouses")]
    [InlineData("GET", "/api/catalog/admin/products")]
    [InlineData("GET", "/api/catalog/admin/products/deleted")]
    public async Task Customer_role_cannot_execute_admin_operations(string method, string path)
    {
        await using var factory = new SecurityTestApiFactory();
        using var customer = factory.CreateAuthenticatedClient("customer-1", AuthRoles.Customer);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await customer.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unmatched_routes_return_404_even_with_fallback_authorization_policy()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/non-existent-security-route");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Cors_allows_configured_spa_origin_and_blocks_untrusted_origins()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        using var allowedPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/orders");
        allowedPreflight.Headers.Add("Origin", "https://shop.northstar.test");
        allowedPreflight.Headers.Add("Access-Control-Request-Method", "GET");
        allowedPreflight.Headers.Add("Access-Control-Request-Headers", "Authorization, Idempotency-Key");

        using var allowedResponse = await client.SendAsync(allowedPreflight);
        Assert.Equal(HttpStatusCode.NoContent, allowedResponse.StatusCode);
        Assert.Equal("https://shop.northstar.test", Assert.Single(allowedResponse.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Equal("true", Assert.Single(allowedResponse.Headers.GetValues("Access-Control-Allow-Credentials")));

        using var evilPreflight = new HttpRequestMessage(HttpMethod.Options, "/api/orders");
        evilPreflight.Headers.Add("Origin", "https://evil.attacker.test");
        evilPreflight.Headers.Add("Access-Control-Request-Method", "GET");

        using var evilResponse = await client.SendAsync(evilPreflight);
        Assert.False(evilResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
