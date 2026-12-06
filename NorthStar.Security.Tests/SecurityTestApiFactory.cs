using System.Net.Http.Headers;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStarRebuilt;

namespace NorthStar.Security.Tests;

internal sealed class SecurityTestApiFactory(
    string environment = "Production",
    Dictionary<string, string?>? extraConfig = null) : WebApplicationFactory<Program>
{
    internal const string JwtIssuer = "NorthStar.Security.Api";
    internal const string JwtAudience = "NorthStar.Security.Client";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal string PreviousJwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    internal HttpClient CreateAuthenticatedClient(string subject, params string[] roles)
    {
        var client = CreateClient();
        var issuer = Services.GetRequiredService<IAccessTokenIssuer>();
        var token = issuer.Issue(subject, $"{subject}@example.test", roles.Length == 0 ? [AuthRoles.Customer] : roles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return client;
    }

    internal string CreateCustomJwt(
        string? secretKeyBase64 = null,
        string? issuer = null,
        string? audience = null,
        DateTime? expiresUtc = null,
        string? subject = "custom-user",
        string[]? roles = null,
        bool includeSub = true)
    {
        var key = new SymmetricSecurityKey(Convert.FromBase64String(secretKeyBase64 ?? JwtSecretKey));
        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Email] = "custom@example.test",
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            ["role"] = roles ?? [AuthRoles.Customer]
        };

        if (includeSub && subject is not null)
            claims[JwtRegisteredClaimNames.Sub] = subject;

        var now = DateTime.UtcNow;
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer ?? JwtIssuer,
            Audience = audience ?? JwtAudience,
            IssuedAt = now.AddMinutes(-5),
            NotBefore = now.AddMinutes(-5),
            Expires = expiresUtc ?? now.AddMinutes(10),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256),
            Claims = claims
        };

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var hostConfig = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = "Server=unused;Database=SecurityTests;Integrated Security=True;TrustServerCertificate=True",
            [HostDefaults.EnvironmentKey] = environment,
            ["DatabaseLogging:Enabled"] = "false",
            ["LogRetention:Enabled"] = "false",
            ["Payments:EnableBackgroundWorkers"] = "false",
            ["Orders:EnableBackgroundWorkers"] = "false",
            ["Inventory:EnableBackgroundWorkers"] = "false",
            ["RefreshTokens:EnableCleanupWorker"] = "false"
        };

        if (extraConfig is not null)
        {
            foreach (var pair in extraConfig)
                hostConfig[pair.Key] = pair.Value;
        }

        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(hostConfig));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var appConfig = new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:SecretKey"] = JwtSecretKey,
                ["Jwt:PreviousSecretKey"] = PreviousJwtSecretKey,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["DatabaseLogging:Enabled"] = "false",
                ["LogRetention:Enabled"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false",
                ["Security:Cors:AllowedOrigins:0"] = "https://shop.northstar.test",
                ["Security:Cors:AllowCredentials"] = "true"
            };

            if (extraConfig is not null)
            {
                foreach (var pair in extraConfig)
                    appConfig[pair.Key] = pair.Value;
            }

            configuration.AddInMemoryCollection(appConfig);
        });
    }
}
