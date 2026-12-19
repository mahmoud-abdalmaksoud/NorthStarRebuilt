using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Admin.Auditing;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Auth.Staff;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Orders;
using NorthStar.Persistence.Payments;
using NorthStar.Persistence.Wishlist;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Admin.Tests;

internal sealed class MutableTimeProvider(DateTimeOffset initialUtc) : TimeProvider
{
    private DateTimeOffset _now = initialUtc;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    public void SetUtcNow(DateTimeOffset utcNow) => _now = utcNow;
}

[CollectionDefinition(Name)]
public sealed class AdminApiTestCollection : ICollectionFixture<AdminApiTestFactory>
{
    public const string Name = "AdminApi";
}

public sealed class AdminSqlServerFactAttribute : FactAttribute
{
    private const string DefaultLocalDbProbe =
        "Server=(localdb)\\TestDB;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=10";

    private static readonly Lazy<bool> AdminLocalDbAvailable = new(() =>
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var connection = new SqlConnection(DefaultLocalDbProbe);
            connection.Open();
            return true;
        }
        catch (Exception exception) when (exception is SqlException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    });

    internal static string? SkipReason =>
        SqlServerTestDatabase.IsRequiredInEnvironment
        || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NORTHSTAR_TEST_SQLSERVER"))
        || AdminLocalDbAvailable.Value
            ? null
            : "SQL Server integration test unavailable: (localdb)\\TestDB cannot be opened. Set NORTHSTAR_TEST_SQLSERVER to a test server connection.";

    public AdminSqlServerFactAttribute() => Skip = SkipReason;
}

public sealed class AdminApiTestFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string DatabasePrefix = "NorthStarAdminTests_";
    // Anchor the mutable test clock to current UTC (truncated to whole seconds) so HttpClient's
    // CookieContainer—which checks cookie Expires against real wall-clock DateTime.UtcNow—never
    // treats freshly issued staff refresh/XSRF cookies as already expired.
    private static readonly DateTimeOffset InitialClockUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
    private readonly string _databaseName = DatabasePrefix + Guid.NewGuid().ToString("N");
    private readonly string _masterConnectionString;
    private readonly string _connectionString;
    private bool _ownsDatabase;
    private bool _databaseInitialized;
    private string? _resetScript;

    internal const string JwtIssuer = "NorthStar.AdminTest.Api";
    internal const string CustomerAudience = "NorthStar.AdminTest.Client";
    internal const string StaffAudience = "NorthStar.AdminTest.Admin";

    internal string JwtSecretKey { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    internal MutableTimeProvider Clock { get; } = new(InitialClockUtc);
    internal string ConnectionString => _connectionString;

    public AdminApiTestFactory()
    {
        var supplied = Environment.GetEnvironmentVariable("NORTHSTAR_TEST_SQLSERVER");
        var defaultConn = "Server=(localdb)\\TestDB;Database=master;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=60";
        var builder = new SqlConnectionStringBuilder(string.IsNullOrWhiteSpace(supplied) ? defaultConn : supplied);
        builder.InitialCatalog = "master";
        builder.ConnectTimeout = Math.Max(builder.ConnectTimeout, 60);
        builder.PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock;
        _masterConnectionString = builder.ConnectionString;
        builder.InitialCatalog = _databaseName;
        _connectionString = builder.ConnectionString;
    }

    public Task InitializeAsync() =>
        AdminSqlServerFactAttribute.SkipReason is not null
            ? Task.CompletedTask
            : InitializeDatabaseAsync();

    Task IAsyncLifetime.DisposeAsync() => DisposeAsync().AsTask();

    internal async Task InitializeDatabaseAsync()
    {
        if (_databaseInitialized)
            return;

        await SqlServerTestDatabase.CreateDatabaseWithRetryAsync(_masterConnectionString, _databaseName);
        _ownsDatabase = true;

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AuthDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<AuditDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<WishlistDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<PaymentsDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<OrdersDbContext>().Database.MigrateAsync();

        var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
        await provisioning.ProvisionRolesAsync(CancellationToken.None);
        _databaseInitialized = true;
    }

    internal async Task ResetStateAsync()
    {
        await InitializeDatabaseAsync();

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();
        _resetScript ??= await SqlServerTestDatabase.BuildResetScriptAsync(conn, ["auth.AspNetRoles"]);
        if (!string.IsNullOrEmpty(_resetScript))
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandTimeout = 120;
            cmd.CommandText = _resetScript;
            await cmd.ExecuteNonQueryAsync();
        }

        Clock.SetUtcNow(InitialClockUtc);
        if (Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            memoryCache.Clear();
    }

    internal async Task<(HttpClient Client, StaffPublicAuthResponse Session, string TotpSecret, CookieContainer Cookies)>
        CreateAuthenticatedStaffClientAsync(
            string email,
            string displayName,
            params string[] roles)
    {
        var totpSecret = TotpService.GenerateBase32Secret();
        const string password = "Staff-Password-123!@#";

        await using (var scope = Services.CreateAsyncScope())
        {
            var provisioning = scope.ServiceProvider.GetRequiredService<AuthProvisioning>();
            await provisioning.ProvisionStaffAsync(
                email,
                password,
                displayName,
                roles.Length == 0 ? [StaffRoles.SuperAdmin] : roles,
                totpSecret,
                CancellationToken.None);
        }

        var cookies = new CookieContainer();
        var client = CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });

        using var loginRes = await client.PostAsJsonAsync("/api/admin/auth/login", new { email, password });
        loginRes.EnsureSuccessStatusCode();
        var challenge = (await loginRes.Content.ReadFromJsonAsync<StaffLoginChallengeDto>())!;

        var code = TotpService.ComputeCode(totpSecret, Clock.GetUtcNow());
        using var verifyRes = await client.PostAsJsonAsync("/api/admin/auth/mfa/verify", new { challengeId = challenge.ChallengeId, code });
        verifyRes.EnsureSuccessStatusCode();
        CaptureCookies(verifyRes, client.BaseAddress!, cookies);
        var auth = (await verifyRes.Content.ReadFromJsonAsync<StaffPublicAuthResponse>())!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        return (client, auth, totpSecret, cookies);
    }

    internal static void CaptureCookies(HttpResponseMessage response, Uri baseUri, CookieContainer container)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
            return;
        foreach (var header in setCookies)
            container.SetCookies(baseUri, header);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = _connectionString,
            ["ConnectionStrings:Redis"] = "",
            ["Caching:Redis:Enabled"] = "false",
            ["Elasticsearch:Enabled"] = "false",
            ["Elasticsearch:AutoIndexOnStartup"] = "false",
            ["SemanticSearch:Enabled"] = "false",
            ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
            ["DatabaseLogging:Enabled"] = "false",
            ["LogRetention:Enabled"] = "false",
            ["Audit:EnableRetentionWorker"] = "false",
            ["Payments:EnableBackgroundWorkers"] = "false",
            ["Orders:EnableBackgroundWorkers"] = "false",
            ["Inventory:EnableBackgroundWorkers"] = "false",
            ["RefreshTokens:EnableCleanupWorker"] = "false"
        }));
        return base.CreateHost(builder);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Catalog"] = _connectionString,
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
            ["Jwt:Audience"] = CustomerAudience,
            ["Jwt:SecretKey"] = JwtSecretKey,
            ["Jwt:AccessTokenExpirationMinutes"] = "15",
            ["StaffJwt:Audience"] = StaffAudience,
            ["StaffJwt:AccessTokenExpirationMinutes"] = "10",
            ["StaffJwt:IdleTimeoutMinutes"] = "30",
            ["StaffJwt:AbsoluteTimeoutHours"] = "8",
            ["StaffJwt:FreshMfaWindowMinutes"] = "5",
            ["StaffJwt:RequireMfa"] = "true",
            ["DatabaseLogging:Enabled"] = "false",
            ["LogRetention:Enabled"] = "false",
            ["Audit:EnableRetentionWorker"] = "false",
            ["Payments:EnableBackgroundWorkers"] = "false",
            ["Orders:EnableBackgroundWorkers"] = "false",
            ["Inventory:EnableBackgroundWorkers"] = "false",
            ["RefreshTokens:EnableCleanupWorker"] = "false",
            ["Security:RateLimiting:CredentialPermitsPerMinute"] = "5000",
            ["Security:RateLimiting:GlobalAuthenticatedPermitsPerMinute"] = "5000",
            ["Security:RateLimiting:GlobalAnonymousPermitsPerMinute"] = "5000",
            ["Security:RateLimiting:CheckoutPermitsPerMinute"] = "5000",
            ["Security:RateLimiting:CatalogSearchPermitsPerMinute"] = "5000"
        }));
        builder.ConfigureServices(services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(Clock));
        });
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (!_ownsDatabase) return;
        await using (var poolConn = new SqlConnection(_connectionString))
        {
            SqlConnection.ClearPool(poolConn);
        }
        await using var conn = new SqlConnection(_masterConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandTimeout = 120;
        cmd.CommandText = $"ALTER DATABASE [{_databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_databaseName}]";
        await cmd.ExecuteNonQueryAsync();
        _ownsDatabase = false;
    }
}
