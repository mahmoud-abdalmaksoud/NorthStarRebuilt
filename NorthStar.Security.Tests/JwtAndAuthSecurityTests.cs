using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace NorthStar.Security.Tests;

public sealed class JwtAndAuthSecurityTests
{
    [Fact]
    public async Task Expired_jwt_is_rejected_with_401()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        var expiredToken = factory.CreateCustomJwt(expiresUtc: DateTime.UtcNow.AddMinutes(-2));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expiredToken);

        using var response = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Wrong_issuer_audience_or_signing_key_jwt_is_rejected_with_401()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        var badKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        string[] invalidTokens =
        [
            factory.CreateCustomJwt(issuer: "Evil.Issuer"),
            factory.CreateCustomJwt(audience: "Evil.Audience"),
            factory.CreateCustomJwt(secretKeyBase64: badKey),
            // alg: none attack
            Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}")).TrimEnd('=') + "." +
            Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"sub\":\"attacker\",\"role\":[\"Admin\"]}")).TrimEnd('=') + "."
        ];

        foreach (var token in invalidTokens)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/orders");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task Jwt_without_sub_claim_is_rejected_with_403()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        var missingSub = factory.CreateCustomJwt(includeSub: false);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", missingSub);

        using var response = await client.GetAsync("/api/orders");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Previous_signing_key_is_accepted_during_zero_downtime_key_rotation()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        var rotatedToken = factory.CreateCustomJwt(secretKeyBase64: factory.PreviousJwtSecretKey, subject: "rotated-user");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rotatedToken);

        // Hits Payments validation (returns 400 for Guid.Empty) AFTER passing JWT authentication & authorization!
        using var response = await client.PostAsync(
            $"/api/payments/orders/{Guid.Empty}/checkout-session",
            content: null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Oversized_login_password_exceeding_128_chars_is_rejected_before_pbkdf2()
    {
        await using var factory = new SecurityTestApiFactory();
        using var client = factory.CreateClient();

        var payload = new { email = "victim@example.test", password = new string('P', 250) };
        using var response = await client.PostAsJsonAsync("/api/auth/login", payload);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("auth.validation", body);
    }

    [Fact]
    public async Task ValidationBehavior_is_registered_only_once_across_all_modular_monolith_contexts()
    {
        await using var factory = new SecurityTestApiFactory();
        using var scope = factory.Services.CreateScope();

        var behaviors = scope.ServiceProvider
            .GetServices<IPipelineBehavior<NorthStar.Application.Auth.Commands.LoginCommand, Result<NorthStar.Application.Auth.AuthSession>>>()
            .Where(b => b.GetType().IsGenericType && b.GetType().GetGenericTypeDefinition() == typeof(ValidationBehavior<,>))
            .ToArray();

        Assert.Single(behaviors);
    }
}
