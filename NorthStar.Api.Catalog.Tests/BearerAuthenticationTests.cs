using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Queries;
using NorthStar.Infrastructure.Auth;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

[Collection(CatalogContractCollection.Name)]
public sealed class BearerAuthenticationTests(HttpContractFixture fixture)
{
    private const string SubjectPath = "/api/auth/me";
    private const string AdminPath = "/api/catalog/admin/products";
    private const string UserId = "test-user";
    private const string Email = "user@example.test";

    [Fact]
    public async Task Bearer_middleware_loads_the_subject_and_enforces_role_authorization()
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();

        using var missing = await client.GetAsync(SubjectPath);
        await HttpContractTests.AssertProblem(missing, 401);
        Assert.Equal("Bearer", Assert.Single(missing.Headers.WwwAuthenticate).Scheme);
        Assert.Null(sender.LastRequest);

        var customer = issuer.Issue(UserId, Email, [AuthRoles.Customer]);
        using var subject = await GetBearerAsync(client, SubjectPath, customer.Token);
        Assert.Equal(HttpStatusCode.OK, subject.StatusCode);
        Assert.Equal(UserId, (await subject.Content.ReadFromJsonAsync<AuthUser>())?.Id);
        Assert.Equal(new GetCurrentUserQuery(UserId), sender.LastRequest);
        using var forbidden = await GetBearerAsync(client, AdminPath, customer.Token);
        await HttpContractTests.AssertProblem(forbidden, 403);

        // Legacy customer-audience tokens carrying Admin role must be rejected on admin routes.
        var legacyAdmin = issuer.Issue(UserId, Email, [AuthRoles.Admin]);
        using var legacyRejected = await GetBearerAsync(client, AdminPath, legacyAdmin.Token);
        await HttpContractTests.AssertProblem(legacyRejected, 403);

        // Verified staff tokens with appropriate permissions are allowed.
        var staffToken = factory.IssueStaffToken(UserId, Email);
        using var allowed = await GetBearerAsync(client, AdminPath, staffToken);
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("future")]
    [InlineData("issuer")]
    [InlineData("audience")]
    [InlineData("wrong-key")]
    [InlineData("tampered")]
    public async Task Invalid_bearer_tokens_are_rejected(string invalidity)
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateClient();

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = invalidity == "issuer" ? "Other.Api" : CatalogApiFactory.JwtIssuer,
            ["Jwt:Audience"] = invalidity == "audience" ? CatalogApiFactory.JwtAudience + "/" : CatalogApiFactory.JwtAudience,
            ["Jwt:SecretKey"] = invalidity == "wrong-key"
                ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) : factory.JwtSecretKey
        }).Build();
        var now = invalidity switch
        {
            "expired" => DateTimeOffset.UtcNow.AddHours(-1),
            "future" => DateTimeOffset.UtcNow.AddHours(1),
            _ => DateTimeOffset.UtcNow
        };
        using var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(new FixedTimeProvider(now))
            .AddAccessTokenIssuance(configuration)
            .BuildServiceProvider();
        var token = services.GetRequiredService<IAccessTokenIssuer>().Issue(UserId, Email, [AuthRoles.Admin]).Token;
        if (invalidity == "tampered")
        {
            var signatureStart = token.LastIndexOf('.') + 1;
            var changed = token[signatureStart] == 'A' ? 'B' : 'A';
            token = token[..signatureStart] + changed + token[(signatureStart + 1)..];
        }

        using var response = await GetBearerAsync(client, SubjectPath, token);
        await HttpContractTests.AssertProblem(response, 401);
        Assert.Null(Assert.Single(response.Headers.WwwAuthenticate).Parameter);
        Assert.Null(sender.LastRequest);
    }

    [Fact]
    public async Task Signed_tokens_without_a_usable_subject_cannot_access_user_or_admin_endpoints()
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var token = issuer.Issue(" ", Email, [AuthRoles.Admin]);

        using var me = await GetBearerAsync(client, SubjectPath, token.Token);
        await HttpContractTests.AssertProblem(me, 403);
        using var admin = await GetBearerAsync(client, AdminPath, token.Token);
        await HttpContractTests.AssertProblem(admin, 403);
        Assert.Null(sender.LastRequest);
    }

    [Theory]
    [InlineData("Jwt:SecretKey", "")]
    [InlineData("Jwt:SecretKey", "invalid-base64!")]
    [InlineData("Jwt:SecretKey", "c2hvcnQ=")]
    [InlineData("Jwt:Issuer", " ")]
    [InlineData("Jwt:Audience", " ")]
    [InlineData("Jwt:AccessTokenExpirationMinutes", "0")]
    [InlineData("Jwt:AccessTokenExpirationMinutes", "61")]
    public async Task Invalid_jwt_configuration_fails_host_startup(string key, string value)
    {
        await using var root = new CatalogApiFactory();
        await using var factory = root.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })));

        var error = Assert.Throws<OptionsValidationException>(() => factory.CreateClient());
        Assert.Contains(error.Failures, failure => failure.StartsWith(key, StringComparison.Ordinal));
        if (!string.IsNullOrWhiteSpace(value) && key == "Jwt:SecretKey")
            Assert.DoesNotContain(value, error.ToString(), StringComparison.Ordinal);
    }

    private static async Task<HttpResponseMessage> GetBearerAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
