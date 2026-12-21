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

namespace NorthStar.Integration.Wishlist.Tests;

public sealed class WishlistHttpContractFixture : IAsyncLifetime
{
    internal CatalogApiFactory Factory { get; } = new(relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class WishlistHttpContractTests(WishlistHttpContractFixture fixture) : IClassFixture<WishlistHttpContractFixture>
{
    [Theory]
    [InlineData("GET", "/api/wishlist")]
    [InlineData("POST", "/api/wishlist/items")]
    [InlineData("DELETE", "/api/wishlist/items/11111111-1111-1111-1111-111111111111")]
    [InlineData("DELETE", "/api/wishlist/items")]
    [InlineData("GET", "/api/wishlist/items/11111111-1111-1111-1111-111111111111/exists")]
    public async Task Wishlist_endpoints_challenge_anonymous_requests(string method, string path)
    {
        using var client = fixture.Factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        using var response = await client.SendAsync(request);

        await AssertProblem(response, HttpStatusCode.Unauthorized, "http.401");
        Assert.Contains(response.Headers.WwwAuthenticate, value => value.Scheme == "Bearer");
    }

    [Fact]
    public async Task Binding_and_validation_failures_use_shared_problem_details()
    {
        using var client = CreateCustomerClient(fixture.Factory, "owner");
        using var emptyProduct = await client.PostAsJsonAsync("/api/wishlist/items", new { productId = Guid.Empty });
        await AssertProblem(emptyProduct, HttpStatusCode.BadRequest, "wishlist.validation", "productId");

        using var malformedProduct = await client.PostAsJsonAsync("/api/wishlist/items", new { productId = "invalid" });
        await AssertProblem(malformedProduct, HttpStatusCode.BadRequest, "http.binding", "productId");

        using var invalidPaging = await client.GetAsync("/api/wishlist?pageSize=101");
        await AssertProblem(invalidPaging, HttpStatusCode.BadRequest, "wishlist.validation", "pageSize");
    }

    [Fact]
    public async Task Wishlist_routes_are_documented_with_bearer_authentication()
    {
        await using var factory = new CatalogApiFactory(environment: "Development");
        using var client = factory.CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var routes = document.RootElement.GetProperty("paths");
        foreach (var (path, method) in new[]
        {
            ("/api/wishlist", "get"), ("/api/wishlist/items", "post"), ("/api/wishlist/items", "delete"),
            ("/api/wishlist/items/{productId}", "delete"), ("/api/wishlist/items/{productId}/exists", "get")
        })
        {
            var operation = routes.GetProperty(path).GetProperty(method);
            Assert.True(Assert.Single(operation.GetProperty("security").EnumerateArray()).TryGetProperty("Bearer", out _));
        }
    }

    [Fact]
    public async Task Wishlist_initialization_is_development_only()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--initialize-wishlist"
        ]));
        Assert.Contains("only available in Development", failure.Message);
    }

    [Fact]
    public async Task Host_rejects_nonpositive_wishlist_capacity()
    {
        var failure = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => Program.Main(
        [
            "--environment", "Production",
            "--ConnectionStrings:Catalog", "Server=127.0.0.1,1;Database=InitializationTests;Integrated Security=True;Connect Timeout=1",
            "--Wishlist:MaxItems", "0"
        ]));
        Assert.Contains("Wishlist:MaxItems", failure.Message);
    }

    internal static HttpClient CreateCustomerClient(CatalogApiFactory factory, string customerId)
    {
        var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue(customerId, "wishlist-customer@example.test", [AuthRoles.Customer]);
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
