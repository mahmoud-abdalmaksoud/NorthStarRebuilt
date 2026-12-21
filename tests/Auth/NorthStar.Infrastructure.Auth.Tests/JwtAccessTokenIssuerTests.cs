using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class JwtAccessTokenIssuerTests
{
    [Theory]
    [InlineData(null, 15)]
    [InlineData("37", 37)]
    public void Issued_access_tokens_carry_the_configured_claims_and_lifetime(string? configuredMinutes, int expectedMinutes)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "Test.Api",
            ["Jwt:Audience"] = "Test.Client",
            ["Jwt:SecretKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        };
        if (configuredMinutes is not null) values["Jwt:AccessTokenExpirationMinutes"] = configuredMinutes;

        var now = new DateTimeOffset(2026, 11, 21, 11, 30, 0, 275, TimeSpan.Zero);
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        using var services = new ServiceCollection()
            .AddSingleton<TimeProvider>(new FixedTimeProvider(now))
            .AddAccessTokenIssuance(new ConfigurationBuilder().AddInMemoryCollection(values).Build())
            .BuildServiceProvider();
        var issuer = services.GetRequiredService<IAccessTokenIssuer>();
        var roles = new[] { AuthRoles.Admin, AuthRoles.Customer };

        var issued = issuer.Issue("user-123", "user@example.test", roles);
        var token = new JsonWebToken(issued.Token);
        Assert.Equal("HS256", token.Alg);
        Assert.Equal("user-123", token.Subject);
        Assert.Equal("user@example.test", Assert.Single(token.Claims, claim => claim.Type == JwtRegisteredClaimNames.Email).Value);
        Assert.Equal(roles, token.Claims.Where(claim => claim.Type == "role").Select(claim => claim.Value));
        Assert.Equal("Test.Api", token.Issuer);
        Assert.Equal("Test.Client", Assert.Single(token.Audiences));
        Assert.Equal(issuedAt.UtcDateTime, token.IssuedAt);
        Assert.Equal(issuedAt.UtcDateTime, token.ValidFrom);
        Assert.Equal(issuedAt.AddMinutes(expectedMinutes), issued.ExpiresAt);
        Assert.Equal(issued.ExpiresAt.UtcDateTime, token.ValidTo);
        Assert.True(Guid.TryParseExact(token.Id, "N", out _));
        Assert.NotEqual(token.Id, new JsonWebToken(issuer.Issue("user-123", "user@example.test", roles).Token).Id);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
