using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt.HealthChecks;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class UnreachableDatabaseApiFixture : IAsyncLifetime
{
    internal const string UnreachableConnection =
        "Server=127.0.0.1,1;Database=HealthCheckTests;User ID=health-probe-user;Password=super-secret-do-not-disclose;Connect Timeout=1;ConnectRetryCount=0;TrustServerCertificate=True";

    internal CatalogApiFactory Factory { get; } = new(UnreachableConnection, relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;
    public Task DisposeAsync() => Factory.DisposeAsync().AsTask();
}

public sealed class DatabaseHealthCheckTests(UnreachableDatabaseApiFixture unreachable, ReusableSqlDatabaseFixture dbFixture)
    : IClassFixture<UnreachableDatabaseApiFixture>, IClassFixture<ReusableSqlDatabaseFixture>
{
    private const string UnreachableConnection = UnreachableDatabaseApiFixture.UnreachableConnection;

    [Fact]
    public void Health_check_registrations_include_database_with_expected_tags_and_no_duplicates()
    {
        var options = unreachable.Factory.Services.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;

        var names = options.Registrations.Select(registration => registration.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var databaseRegistration = Assert.Single(options.Registrations, registration => registration.Name == "database");
        Assert.Equal(HealthStatus.Unhealthy, databaseRegistration.FailureStatus);
        Assert.Contains("ready", databaseRegistration.Tags);
        Assert.Contains("database", databaseRegistration.Tags);
    }

    [Fact]
    public async Task Api_health_returns_503_and_safe_json_when_database_is_unavailable()
    {
        using var client = unreachable.Factory.CreateClient();

        using var response = await client.GetAsync("/api/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        Assert.DoesNotContain("super-secret-do-not-disclose", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("health-probe-user", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("127.0.0.1", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SqlException", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("stackTrace", body, StringComparison.OrdinalIgnoreCase);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("Unhealthy", root.GetProperty("status").GetString());
        AssertValidDuration(root.GetProperty("totalDuration").GetString());

        var checks = root.GetProperty("checks").EnumerateArray().ToArray();
        var databaseCheck = Assert.Single(checks, check => check.GetProperty("name").GetString() == "database");
        Assert.Equal("Unhealthy", databaseCheck.GetProperty("status").GetString());
        Assert.Equal(DatabaseHealthCheck.UnhealthyDescription, databaseCheck.GetProperty("description").GetString());
        AssertValidDuration(databaseCheck.GetProperty("duration").GetString());
    }

    [SqlServerFact]
    public async Task Api_health_returns_200_and_structured_json_when_database_is_available()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var factory = new CatalogApiFactory(fixture.ConnectionString);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
            await database.Database.MigrateAsync();
        }

        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/health");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        Assert.Equal("Healthy", root.GetProperty("status").GetString());
        AssertValidDuration(root.GetProperty("totalDuration").GetString());

        var checks = root.GetProperty("checks").EnumerateArray().ToArray();
        var databaseCheck = Assert.Single(checks, check => check.GetProperty("name").GetString() == "database");
        Assert.Equal("Healthy", databaseCheck.GetProperty("status").GetString());
        Assert.Equal(DatabaseHealthCheck.HealthyDescription, databaseCheck.GetProperty("description").GetString());
        AssertValidDuration(databaseCheck.GetProperty("duration").GetString());
    }

    [Fact]
    public async Task Api_health_executes_only_ready_checks_and_returns_200_for_healthy_and_degraded()
    {
        var nonReadyInvocations = 0;

        await using var healthyFactory = unreachable.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    options.Registrations.Clear();
                    options.Registrations.Add(new HealthCheckRegistration(
                        "database",
                        _ => new DelegateHealthCheck(_ => Task.FromResult(
                            HealthCheckResult.Healthy(DatabaseHealthCheck.HealthyDescription))),
                        HealthStatus.Unhealthy,
                        ["ready", "database"]));
                    options.Registrations.Add(new HealthCheckRegistration(
                        "non-ready-check",
                        _ => new DelegateHealthCheck(_ =>
                        {
                            Interlocked.Increment(ref nonReadyInvocations);
                            return Task.FromResult(HealthCheckResult.Unhealthy("Should not execute."));
                        }),
                        HealthStatus.Unhealthy,
                        ["live"]));
                });
            }));

        using var healthyClient = healthyFactory.CreateClient();
        using var healthyResponse = await healthyClient.GetAsync("/api/health");
        var healthyBody = await healthyResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, healthyResponse.StatusCode);
        Assert.Equal("application/json", healthyResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, nonReadyInvocations);

        using (var document = JsonDocument.Parse(healthyBody))
        {
            var root = document.RootElement;
            Assert.Equal("Healthy", root.GetProperty("status").GetString());
            AssertValidDuration(root.GetProperty("totalDuration").GetString());

            var checks = root.GetProperty("checks").EnumerateArray().ToArray();
            var check = Assert.Single(checks);
            Assert.Equal("database", check.GetProperty("name").GetString());
            Assert.Equal("Healthy", check.GetProperty("status").GetString());
            Assert.Equal(DatabaseHealthCheck.HealthyDescription, check.GetProperty("description").GetString());
            AssertValidDuration(check.GetProperty("duration").GetString());
        }

        await using var degradedFactory = unreachable.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services =>
            {
                services.PostConfigure<HealthCheckServiceOptions>(options =>
                {
                    options.Registrations.Clear();
                    options.Registrations.Add(new HealthCheckRegistration(
                        "database",
                        _ => new DelegateHealthCheck(_ => Task.FromResult(
                            HealthCheckResult.Degraded("Database latency is elevated."))),
                        HealthStatus.Unhealthy,
                        ["ready", "database"]));
                    options.Registrations.Add(new HealthCheckRegistration(
                        "non-ready-check",
                        _ => new DelegateHealthCheck(_ =>
                        {
                            Interlocked.Increment(ref nonReadyInvocations);
                            return Task.FromResult(HealthCheckResult.Unhealthy("Should not execute."));
                        }),
                        HealthStatus.Unhealthy,
                        ["internal"]));
                });
            }));

        using var degradedClient = degradedFactory.CreateClient();
        using var degradedResponse = await degradedClient.GetAsync("/api/health");
        var degradedBody = await degradedResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, degradedResponse.StatusCode);
        Assert.Equal("application/json", degradedResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, nonReadyInvocations);

        using (var document = JsonDocument.Parse(degradedBody))
        {
            var root = document.RootElement;
            Assert.Equal("Degraded", root.GetProperty("status").GetString());
            AssertValidDuration(root.GetProperty("totalDuration").GetString());

            var check = Assert.Single(root.GetProperty("checks").EnumerateArray());
            Assert.Equal("database", check.GetProperty("name").GetString());
            Assert.Equal("Degraded", check.GetProperty("status").GetString());
            Assert.Equal("Database latency is elevated.", check.GetProperty("description").GetString());
            AssertValidDuration(check.GetProperty("duration").GetString());
        }
    }

    [Fact]
    public async Task DatabaseHealthCheck_rethrows_OperationCanceledException_when_token_is_cancelled()
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(UnreachableConnection)
            .Options;
        await using var dbContext = new CatalogDbContext(options);
        var logger = new RecordingLogger<DatabaseHealthCheck>();
        var healthCheck = new DatabaseHealthCheck(dbContext, logger);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            healthCheck.CheckHealthAsync(new HealthCheckContext(), cts.Token));
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task DatabaseHealthCheck_logs_unexpected_exception_and_returns_safe_unhealthy_result()
    {
        var options = new DbContextOptionsBuilder<CatalogDbContext>()
            .UseSqlServer(UnreachableConnection)
            .Options;
        var dbContext = new CatalogDbContext(options);
        await dbContext.DisposeAsync();

        var logger = new RecordingLogger<DatabaseHealthCheck>();
        var healthCheck = new DatabaseHealthCheck(dbContext, logger);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal(DatabaseHealthCheck.UnhealthyDescription, result.Description);
        Assert.Null(result.Exception);

        var logEntry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Error, logEntry.Level);
        Assert.IsType<ObjectDisposedException>(logEntry.Exception);
    }

    [SqlServerFact]
    public async Task DatabaseHealthCheck_returns_healthy_for_reachable_database_without_querying_tables()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var dbContext = fixture.CreateContext();
        var logger = new RecordingLogger<DatabaseHealthCheck>();
        var healthCheck = new DatabaseHealthCheck(dbContext, logger);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(DatabaseHealthCheck.HealthyDescription, result.Description);
        Assert.Empty(logger.Entries);
    }

    private static void AssertValidDuration(string? value)
    {
        Assert.False(string.IsNullOrWhiteSpace(value));
        Assert.True(
            TimeSpan.TryParseExact(value, @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture, out _),
            $"Expected duration in 'hh:mm:ss.fff' format, got '{value}'.");
    }

    private sealed class DelegateHealthCheck(Func<CancellationToken, Task<HealthCheckResult>> handler) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            handler(cancellationToken);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, exception, formatter(state, exception)));
    }
}
