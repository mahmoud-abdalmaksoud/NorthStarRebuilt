using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Integration.Cart.Tests;

public sealed class CartHttpContractFixture : IAsyncLifetime
{
    internal CatalogApiFactory Factory { get; } = new(relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class CartHttpContractTests(CartHttpContractFixture fixture) : IClassFixture<CartHttpContractFixture>
{
    [Theory]
    [InlineData("GET", "/api/cart")]
    [InlineData("POST", "/api/cart/items")]
    [InlineData("PUT", "/api/cart/items/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/cart/items/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/cart/items")]
    public async Task Cart_endpoints_challenge_unauthenticated_requests(string method, string path)
    {
        using var client = fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await client.SendAsync(request);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "http.401");
        Assert.Contains(response.Headers.WwwAuthenticate, value => value.Scheme == "Bearer");
    }

    [Fact]
    public async Task Authenticated_invalid_data_uses_shared_binding_and_validation_problem_details()
    {
        using var client = CreateCustomerClient(fixture.Factory, "cart-owner");
        using var invalid = await client.PostAsJsonAsync("/api/cart/items", new { productId = Guid.Empty, quantity = 1 });
        await AssertProblem(invalid, HttpStatusCode.BadRequest, "cart.validation", "productId");

        using var invalidQuantity = await client.PutAsJsonAsync($"/api/cart/items/{Guid.NewGuid()}", new { quantity = 0 });
        await AssertProblem(invalidQuantity, HttpStatusCode.BadRequest, "cart.validation", "quantity");

        using var badBinding = await client.PostAsJsonAsync("/api/cart/items", new { productId = "invalid", quantity = 1 });
        await AssertProblem(badBinding, HttpStatusCode.BadRequest, "http.binding", "productId");
    }

    [Fact]
    public async Task Cart_routes_are_described_with_bearer_security()
    {
        await using var factory = new CatalogApiFactory(environment: "Development");
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var routes = document.RootElement.GetProperty("paths");
        foreach (var (route, method) in new[]
        {
            ("/api/cart", "get"), ("/api/cart/items", "post"), ("/api/cart/items/{itemId}", "put"),
            ("/api/cart/items/{itemId}", "delete"), ("/api/cart/items", "delete")
        })
        {
            var operation = routes.GetProperty(route).GetProperty(method);
            var requirement = Assert.Single(operation.GetProperty("security").EnumerateArray());
            Assert.True(requirement.TryGetProperty("Bearer", out _));
        }
    }

    [Fact]
    public async Task Cart_initialization_is_development_only()
    {
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--initialize-cart"
        ]));
        Assert.Contains("only available in Development", exception.Message);
    }

    internal static HttpClient CreateCustomerClient(CatalogApiFactory factory, string userId)
    {
        var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue(userId, "customer@example.test", [AuthRoles.Customer]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    internal static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code, string? field = null)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, body.RootElement.GetProperty("status").GetInt32());
        Assert.True(body.RootElement.TryGetProperty("traceId", out _));
        Assert.Contains(body.RootElement.GetProperty("errors").EnumerateArray(), error =>
            error.GetProperty("code").GetString() == code &&
            (field is null || error.GetProperty("field").GetString() == field));
    }
}
