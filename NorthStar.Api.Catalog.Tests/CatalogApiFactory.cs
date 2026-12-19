using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt;

namespace NorthStar.Api.Catalog.Tests;

internal sealed class CatalogApiFactory(
    string connectionString = "Server=unused;Database=CatalogTransportTests;Integrated Security=True;TrustServerCertificate=True",
    RecordingSender? sender = null,
    string environment = "Production",
    bool useRealAudit = false,
    bool relaxRateLimiting = false,
    int? defaultRequestTimeoutSeconds = null,
    string? redisConnectionString = null,
    IReadOnlyDictionary<string, string?>? extraSettings = null) : WebApplicationFactory<Program>
{
    internal const string JwtIssuer = "NorthStar.Test.Api";
    internal const string JwtAudience = "NorthStar.Test.Client";
    internal const string StaffJwtAudience = "NorthStar.Test.Admin";
    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly ConcurrentDictionary<Guid, StaffSessionValidationResult> _activeStaffSessions = new();

    internal HttpClient CreateAdminClient(params string[] roles)
    {
        var client = CreateClient();
        var token = IssueStaffToken("catalog-test-admin", "admin@example.test", roles);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    internal string IssueStaffToken(string subject, string email, params string[] roles)
    {
        var staffIssuer = Services.GetRequiredService<IStaffAccessTokenIssuer>();
        var effectiveRoles = roles.Length == 0 ? [StaffRoles.SuperAdmin] : roles;
        var sessionId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        _activeStaffSessions[sessionId] = new StaffSessionValidationResult(
            true,
            Guid.NewGuid(),
            subject,
            subject,
            sessionId,
            1,
            now,
            effectiveRoles,
            StaffRolePermissions.ResolvePermissions(effectiveRoles));
        return staffIssuer.Issue(subject, email, subject, sessionId, 1, now, effectiveRoles).Token;
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        SqlServerTestDatabase.EnsureHeavyProcessSlot();

        // Host configuration is forwarded to CreateBuilder(args) before Program reads the connection.
        var hostSettings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = connectionString,
            ["ConnectionStrings:Redis"] = redisConnectionString ?? "",
            ["Caching:Redis:Enabled"] = redisConnectionString is not null ? "true" : "false",
            ["Elasticsearch:Enabled"] = "false",
            ["Elasticsearch:AutoIndexOnStartup"] = "false",
            ["SemanticSearch:Enabled"] = "false",
            ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
            [HostDefaults.EnvironmentKey] = environment,
            ["Payments:Provider"] = "Simulated",
            ["DatabaseLogging:Enabled"] = "false",
            ["LogRetention:Enabled"] = "false",
            ["Audit:EnableRetentionWorker"] = "false",
            ["Auth:EnforceLiveCustomerSuspension"] = "false",
            ["Payments:EnableBackgroundWorkers"] = "false",
            ["Orders:EnableBackgroundWorkers"] = "false",
            ["Inventory:EnableBackgroundWorkers"] = "false",
            ["RefreshTokens:EnableCleanupWorker"] = "false"
        };
        if (defaultRequestTimeoutSeconds.HasValue)
        {
            hostSettings["Security:RequestLimits:DefaultRequestTimeoutSeconds"] = defaultRequestTimeoutSeconds.Value.ToString();
        }
        if (extraSettings is not null)
        {
            foreach (var (key, value) in extraSettings)
            {
                hostSettings[key] = value;
            }
        }
        builder.ConfigureHostConfiguration(configuration => configuration.AddInMemoryCollection(hostSettings));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = redisConnectionString ?? "",
                ["Caching:Redis:Enabled"] = redisConnectionString is not null ? "true" : "false",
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
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["StaffJwt:Audience"] = StaffJwtAudience,
                ["Payments:Provider"] = "Simulated",
                ["DatabaseLogging:Enabled"] = "false",
                ["LogRetention:Enabled"] = "false",
                ["Audit:EnableRetentionWorker"] = "false",
                ["Auth:EnforceLiveCustomerSuspension"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false"
            };
            if (relaxRateLimiting)
            {
                settings["Security:RateLimiting:GlobalAuthenticatedPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:GlobalAnonymousPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CredentialPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CheckoutPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:CatalogSearchPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:WebhookPermitsPerMinute"] = "10000";
                settings["Security:RateLimiting:HealthProbePermitsPerMinute"] = "10000";
            }
            if (extraSettings is not null)
            {
                foreach (var (key, value) in extraSettings)
                {
                    settings[key] = value;
                }
            }
            configuration.AddInMemoryCollection(settings);
        });
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IStaffSessionValidator>();
            services.AddScoped<IStaffSessionValidator>(_ => new StubStaffSessionValidator(_activeStaffSessions));

            if (!useRealAudit)
            {
                services.RemoveAll<IAuditWriter>();
                services.AddScoped<IAuditWriter>(_ => NullAuditWriter.Instance);
            }

            if (sender is not null)
            {
                services.RemoveAll<ISender>();
                services.AddSingleton<ISender>(sender);
            }
        });
    }

    private sealed class StubStaffSessionValidator(
        ConcurrentDictionary<Guid, StaffSessionValidationResult> sessions) : IStaffSessionValidator
    {
        public Task<StaffSessionValidationResult> ValidateAsync(
            string userId,
            Guid sessionId,
            int permissionVersion,
            bool isBackgroundPoll,
            CancellationToken cancellationToken = default)
        {
            if (sessions.TryGetValue(sessionId, out var found) &&
                string.Equals(found.UserId, userId, StringComparison.Ordinal) &&
                found.PermissionVersion == permissionVersion)
            {
                return Task.FromResult(found);
            }

            return Task.FromResult(new StaffSessionValidationResult(
                false, Guid.Empty, string.Empty, string.Empty, Guid.Empty, 0, DateTimeOffset.MinValue, [], [], "Session not active."));
        }
    }
}
