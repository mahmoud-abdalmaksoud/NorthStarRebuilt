using System.Collections.Concurrent;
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
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;
using NorthStarRebuilt;

namespace NorthStar.Security.Tests;

[CollectionDefinition(Name)]
public sealed class DefaultSecurityApiCollection : ICollectionFixture<DefaultSecurityApiFixture>
{
    public const string Name = "DefaultSecurityApi";
}

public sealed class DefaultSecurityApiFixture : IAsyncLifetime
{
    internal SecurityTestApiFactory Factory { get; } = new(relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

internal sealed class SecurityTestApiFactory(
    string environment = "Production",
    Dictionary<string, string?>? extraConfig = null,
    bool relaxRateLimiting = false) : WebApplicationFactory<Program>
{
    internal const string JwtIssuer = "NorthStar.Security.Api";
    internal const string JwtAudience = "NorthStar.Security.Client";
    internal const string StaffAudience = "NorthStar.Security.Admin";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal string PreviousJwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly ConcurrentDictionary<Guid, StaffSessionValidationResult> _activeStaffSessions = new();

    internal HttpClient CreateAuthenticatedClient(string subject, params string[] roles)
    {
        var client = CreateClient();
        var issuer = Services.GetRequiredService<IAccessTokenIssuer>();
        var token = issuer.Issue(subject, $"{subject}@example.test", roles.Length == 0 ? [AuthRoles.Customer] : roles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        return client;
    }

    internal HttpClient CreateStaffClient(string subject, params string[] roles)
    {
        var client = CreateClient();
        var staffIssuer = Services.GetRequiredService<IStaffAccessTokenIssuer>();
        var effectiveRoles = roles.Length == 0 ? [StaffRoles.SuperAdmin] : roles;
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        _activeStaffSessions[sessionId] = new StaffSessionValidationResult(
            true, Guid.NewGuid(), subject, subject, sessionId, 1, now, effectiveRoles,
            StaffRolePermissions.ResolvePermissions(effectiveRoles));
        var (token, _) = staffIssuer.Issue(subject, $"{subject}@northstar.test", subject, sessionId, 1, now, effectiveRoles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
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
            ["ConnectionStrings:Redis"] = "",
            ["Caching:Redis:Enabled"] = "false",
            ["Elasticsearch:Enabled"] = "false",
            ["Elasticsearch:AutoIndexOnStartup"] = "false",
            ["SemanticSearch:Enabled"] = "false",
            ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
            [HostDefaults.EnvironmentKey] = environment,
            ["DatabaseLogging:Enabled"] = "false",
            ["LogRetention:Enabled"] = "false",
            ["Audit:EnableRetentionWorker"] = "false",
            ["Auth:EnforceLiveCustomerSuspension"] = "false",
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
                ["ConnectionStrings:Redis"] = "",
                ["Caching:Redis:Enabled"] = "false",
                ["Elasticsearch:Enabled"] = "false",
                ["Elasticsearch:AutoIndexOnStartup"] = "false",
                ["SemanticSearch:Enabled"] = "false",
                ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
                ["Serilog:MinimumLevel:Default"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStar"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStar.Infrastructure.Caching"] = "Warning",
                ["Serilog:MinimumLevel:Override:NorthStarRebuilt"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.Hosting.Lifetime"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore.ResponseCaching.ResponseCachingMiddleware"] = "Warning",
                ["Serilog:MinimumLevel:Override:Microsoft.Extensions.Caching.Hybrid"] = "Warning",
                ["Jwt:Issuer"] = JwtIssuer,
                ["Jwt:Audience"] = JwtAudience,
                ["Jwt:SecretKey"] = JwtSecretKey,
                ["Jwt:PreviousSecretKey"] = PreviousJwtSecretKey,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["StaffJwt:Audience"] = StaffAudience,
                ["DatabaseLogging:Enabled"] = "false",
                ["LogRetention:Enabled"] = "false",
                ["Audit:EnableRetentionWorker"] = "false",
                ["Auth:EnforceLiveCustomerSuspension"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false",
                ["Security:Cors:AllowedOrigins:0"] = "https://shop.northstar.test",
                ["Security:Cors:AllowCredentials"] = "true"
            };

            if (relaxRateLimiting)
            {
                appConfig["Security:RateLimiting:GlobalAuthenticatedPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:GlobalAnonymousPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:CredentialPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:CheckoutPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:CatalogSearchPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:WebhookPermitsPerMinute"] = "10000";
                appConfig["Security:RateLimiting:HealthProbePermitsPerMinute"] = "10000";
            }

            if (extraConfig is not null)
            {
                foreach (var pair in extraConfig)
                    appConfig[pair.Key] = pair.Value;
            }

            configuration.AddInMemoryCollection(appConfig);
        });
        builder.ConfigureServices(services =>
        {
            var existing = services.Where(s => s.ServiceType == typeof(IStaffSessionValidator)).ToList();
            foreach (var d in existing) services.Remove(d);
            services.AddScoped<IStaffSessionValidator>(_ => new StubStaffSessionValidator(_activeStaffSessions));
        });
    }

    private sealed class StubStaffSessionValidator(ConcurrentDictionary<Guid, StaffSessionValidationResult> sessions) : IStaffSessionValidator
    {
        public Task<StaffSessionValidationResult> ValidateAsync(
            string userId, Guid sessionId, int tokenPermissionVersion, bool isBackgroundPoll, CancellationToken cancellationToken = default)
        {
            if (sessions.TryGetValue(sessionId, out var found) && found.UserId == userId && found.PermissionVersion == tokenPermissionVersion)
                return Task.FromResult(found);

            return Task.FromResult(new StaffSessionValidationResult(
                false, Guid.Empty, string.Empty, string.Empty, Guid.Empty, 0, DateTimeOffset.MinValue, [], [], "UnknownTestSession"));
        }
    }
}
