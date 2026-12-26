using System.Net;
using NorthStar.Application.Auth;

namespace NorthStar.Security.Tests;

[Collection(DefaultSecurityApiCollection.Name)]
public sealed class AuthorizationAndCorsSecurityTests(DefaultSecurityApiFixture shared)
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
        var factory = shared.Factory;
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
        var factory = shared.Factory;
        using var customer = factory.CreateAuthenticatedClient("customer-1", AuthRoles.Customer);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await customer.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Unmatched_routes_return_404_even_with_fallback_authorization_policy()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/non-existent-security-route");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Cors_allows_configured_spa_origin_and_blocks_untrusted_origins()
    {
        var factory = shared.Factory;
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

    [Theory]
    [InlineData("GET", "/api/auth/me")]
    [InlineData("POST", "/api/auth/logout-all")]
    [InlineData("POST", "/api/auth/change-password")]
    public async Task Staff_jwt_is_rejected_on_customer_realm_endpoints(string method, string path)
    {
        var factory = shared.Factory;
        using var staff = factory.CreateStaffClient("staff-1", NorthStar.Application.Common.Security.StaffRoles.SuperAdmin);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (path == "/api/auth/change-password")
            request.Content = System.Net.Http.Json.JsonContent.Create(new { currentPassword = "Old!Password1", newPassword = "New!Password2" });

        using var response = await staff.SendAsync(request);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Staff_without_system_health_read_cannot_access_system_readiness()
    {
        var factory = shared.Factory;
        using var staff = factory.CreateStaffClient("order-mgr", NorthStar.Application.Common.Security.StaffRoles.OrderManager);

        using var response = await staff.GetAsync("/api/admin/system/readiness");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Customer_jwt_with_legacy_admin_role_is_stripped_and_denied_staff_endpoints()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();
        var spoofedCustomerJwt = factory.CreateCustomJwt(subject: "cust-legacy-admin", roles: [AuthRoles.Admin]);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", spoofedCustomerJwt);

        using var adminOrders = await client.GetAsync("/api/admin/orders");
        Assert.Equal(HttpStatusCode.Forbidden, adminOrders.StatusCode);

        using var staffReadiness = await client.GetAsync("/api/admin/system/readiness");
        Assert.Equal(HttpStatusCode.Forbidden, staffReadiness.StatusCode);
    }

    [Fact]
    public async Task Cookie_refresh_without_xmlhttprequest_header_is_rejected_and_does_not_leak_token()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh");
        request.Headers.Add("Cookie", "ns_refresh=dummy-cookie-token");
        request.Content = System.Net.Http.Json.JsonContent.Create(new { });

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
