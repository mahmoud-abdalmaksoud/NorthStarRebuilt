using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Catalog.Products.Queries;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStarRebuilt;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Persistence;
using NorthStarRebuilt.Logging.Retention;
using NorthStarRebuilt.Logging.Security;
using Serilog;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class SerilogSqlServerIntegrationTests(ReusableSqlDatabaseFixture dbFixture) : IClassFixture<ReusableSqlDatabaseFixture>
{
    [SqlServerFact]
    public async Task Logging_migration_creates_table_and_indexes_alongside_catalog_without_affecting_existing_data()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();

        // Migrate CatalogDbContext first and seed an existing product row.
        await using (var catalogDb = new CatalogDbContext(
                         new DbContextOptionsBuilder<CatalogDbContext>()
                             .UseSqlServer(fixture.ConnectionString, sql => sql.MigrationsAssembly("NorthStar.Infrastructure.Catalog"))
                             .Options))
        {
            await catalogDb.Database.MigrateAsync();
            catalogDb.Products.Add(NorthStar.Domain.Products.Product.Create(
                NorthStar.Domain.Products.ValueObjects.ProductId.New(),
                NorthStar.Domain.Products.ValueObjects.ProductName.From("Existing Jacket"),
                NorthStar.Domain.Products.ValueObjects.ProductDescription.From("Preserved across logging migration"),
                NorthStar.Domain.Products.ValueObjects.ProductPrice.From(99.95m),
                NorthStar.Domain.Products.ValueObjects.ProductSku.From("NS-LOG-MIG-001")));
            await catalogDb.SaveChangesAsync();
        }

        // Apply LoggingDbContext migration onto the SAME primary database.
        await using (var loggingDb = CreateLoggingDbContext(fixture.ConnectionString))
        {
            await loggingDb.Database.MigrateAsync();
            Assert.Equal(loggingDb.Database.GetMigrations(), await loggingDb.Database.GetAppliedMigrationsAsync());
        }

        // Verify table, all required columns, and all 4 required indexes exist in dbo.ApplicationLogs.
        await using (var connection = new SqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT COLUMN_NAME
                    FROM INFORMATION_SCHEMA.COLUMNS
                    WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = 'ApplicationLogs'
                    """;
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    columns.Add(reader.GetString(0));
            }

            foreach (var expected in new[]
                     {
                         "Id", "Timestamp", "Level", "Message", "MessageTemplate", "Exception",
                         "SourceContext", "Application", "Environment", "MachineName", "ThreadId",
                         "UserId", "CorrelationId", "TraceId", "RequestPath", "RequestMethod",
                         "StatusCode", "ElapsedMilliseconds", "Properties"
                     })
            {
                Assert.Contains(expected, columns);
            }

            var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT i.name
                    FROM sys.indexes i
                    INNER JOIN sys.tables t ON i.object_id = t.object_id
                    INNER JOIN sys.schemas s ON t.schema_id = s.schema_id
                    WHERE s.name = 'dbo' AND t.name = 'ApplicationLogs' AND i.name IS NOT NULL
                    """;
                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    indexes.Add(reader.GetString(0));
            }

            Assert.Contains("PK_ApplicationLogs", indexes);
            Assert.Contains("IX_ApplicationLogs_Timestamp", indexes);
            Assert.Contains("IX_ApplicationLogs_Level", indexes);
            Assert.Contains("IX_ApplicationLogs_CorrelationId", indexes);
            Assert.Contains("IX_ApplicationLogs_UserId", indexes);
        }

        // Verify rollback & reapply works cleanly AND existing Catalog data is untouched.
        await using (var loggingDb = CreateLoggingDbContext(fixture.ConnectionString))
        {
            await loggingDb.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
            Assert.Empty(await loggingDb.Database.GetAppliedMigrationsAsync());

            await loggingDb.Database.MigrateAsync();
            Assert.NotEmpty(await loggingDb.Database.GetAppliedMigrationsAsync());
        }

        await using (var catalogDb = new CatalogDbContext(
                         new DbContextOptionsBuilder<CatalogDbContext>()
                             .UseSqlServer(fixture.ConnectionString)
                             .Options))
        {
            Assert.Equal(1, await catalogDb.Products.CountAsync());
        }
    }

    [SqlServerFact]
    public async Task All_log_levels_structured_properties_exceptions_masking_and_shutdown_flush_persist_to_main_database()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using (var loggingDb = CreateLoggingDbContext(fixture.ConnectionString))
        {
            await loggingDb.Database.MigrateAsync();
        }

        var correlationId = "corr-levels-" + Guid.NewGuid().ToString("N")[..8];
        var exceptionCorrelationId = "corr-exc-" + Guid.NewGuid().ToString("N")[..8];

        // Configure and run full ASP.NET Core host with Verbose minimum level so all 6 levels persist.
        var sender = new ThrowingOnSpecificQuerySender();
        await using (var factory = new LoggingApiFactory(fixture.ConnectionString, sender))
        {
            // 1. Emit all 6 log levels + structured properties + sensitive data directly through DI Serilog logger.
            var serilogLogger = factory.Services.GetRequiredService<Serilog.ILogger>();
            var corrContext = new CorrelationContext();
            using (corrContext.BeginScope(correlationId, "trace-levels-01", "user-levels-77"))
            {
                serilogLogger.Verbose("Verbose trace event {CustomOrderCode}", "ORD-V1");
                serilogLogger.Debug("Debug diagnostic event {CustomOrderCode}", "ORD-D1");
                serilogLogger.Information("Information business event {CustomOrderCode} Password={Password} Token={AccessToken}",
                    "ORD-I1", "SecretPass123!", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ1MSJ9.sig1234567890");
                serilogLogger.Warning("Warning business event {CustomOrderCode}", "ORD-W1");
                serilogLogger.Error(new InvalidOperationException("Direct error test", new ArgumentException("Inner detail")),
                    "Error event {CustomOrderCode}", "ORD-E1");
                serilogLogger.Fatal("Fatal event {CustomOrderCode}", "ORD-F1");
            }

            // 2. Authenticated HTTP request with supplied Correlation ID.
            using var client = factory.CreateAuthenticatedClient("user-http-99", [AuthRoles.Admin]);
            using var okRequest = new HttpRequestMessage(HttpMethod.Get, "/api/catalog/products");
            okRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, "corr-http-auth-01");
            using var okResponse = await client.SendAsync(okRequest);
            Assert.Equal(HttpStatusCode.OK, okResponse.StatusCode);
            Assert.Equal("corr-http-auth-01", okResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());

            // 2b. Minimal/health endpoint request -> logged at Debug with EndpointName.
            using var healthRequest = new HttpRequestMessage(HttpMethod.Get, "/health/live");
            healthRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, "corr-health-01");
            using var healthResponse = await client.SendAsync(healthRequest);
            Assert.Equal(HttpStatusCode.OK, healthResponse.StatusCode);

            // 3. HTTP request WITHOUT Correlation ID -> auto-generated and returned in response headers.
            using var anonClient = factory.CreateClient();
            using var genResponse = await anonClient.GetAsync("/api/catalog/products");
            Assert.Equal(HttpStatusCode.OK, genResponse.StatusCode);
            var generatedCorrelationId = genResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
            Assert.False(string.IsNullOrWhiteSpace(generatedCorrelationId));

            // 4. Unhandled exception in request pipeline (including embedded secret) -> logged ONCE, sanitized, with stack trace, inner exception, endpoint metadata, correlationId, userId.
            sender.ShouldThrow = true;
            using var failRequest = new HttpRequestMessage(HttpMethod.Get, "/api/catalog/products");
            failRequest.Headers.Add(CorrelationIdMiddleware.HeaderName, exceptionCorrelationId);
            using var failResponse = await client.SendAsync(failRequest);
            Assert.Equal(HttpStatusCode.InternalServerError, failResponse.StatusCode);
            Assert.Equal(exceptionCorrelationId, failResponse.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
            sender.ShouldThrow = false;

            // Dispose factory to verify graceful shutdown flushes all pending batched logs to SQL Server!
        }

        // Verify persisted rows in dbo.ApplicationLogs in the primary database.
        await using var verifyDb = CreateLoggingDbContext(fixture.ConnectionString);
        var allLogs = await verifyDb.ApplicationLogs.AsNoTracking().OrderBy(l => l.Id).ToListAsync();
        Assert.NotEmpty(allLogs);

        // Verify all 6 levels were stored with UTC Timestamp, Application, Environment, MachineName, ThreadId, JSON Properties.
        var levelLogs = allLogs.Where(l => l.CorrelationId == correlationId).ToList();
        var recordedLevels = levelLogs.Select(l => l.Level).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("Verbose", recordedLevels);
        Assert.Contains("Debug", recordedLevels);
        Assert.Contains("Information", recordedLevels);
        Assert.Contains("Warning", recordedLevels);
        Assert.Contains("Error", recordedLevels);
        Assert.Contains("Fatal", recordedLevels);

        var infoLog = levelLogs.Single(l => l.Level == "Information");
        Assert.Equal("NorthStar.Api", infoLog.Application);
        Assert.Equal("Development", infoLog.Environment);
        Assert.Equal(Environment.MachineName, infoLog.MachineName);
        Assert.True(infoLog.ThreadId > 0);
        Assert.Equal("user-levels-77", infoLog.UserId);
        Assert.Equal("trace-levels-01", infoLog.TraceId);
        Assert.True(infoLog.Timestamp <= DateTime.UtcNow.AddMinutes(1));
        Assert.DoesNotContain("SecretPass123!", infoLog.Message ?? string.Empty);
        Assert.DoesNotContain("sig1234567890", infoLog.Message ?? string.Empty);
        Assert.DoesNotContain("SecretPass123!", infoLog.Properties ?? string.Empty);
        Assert.DoesNotContain("sig1234567890", infoLog.Properties ?? string.Empty);
        Assert.Contains(SensitiveDataMasker.RedactedValue, infoLog.Message ?? string.Empty);

        // Verify Properties column is valid JSON containing structured custom property.
        Assert.False(string.IsNullOrWhiteSpace(infoLog.Properties));
        using (var doc = JsonDocument.Parse(infoLog.Properties!))
        {
            Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
            var propsText = doc.RootElement.GetRawText();
            Assert.Contains("ORD-I1", propsText);
        }

        // Verify authenticated HTTP request log captured method, path, status, elapsed ms, correlation ID, trace ID, user ID,
        // plus DiagnosticContext enrichment (ControllerName, ActionName, EndpointName, RequestScheme, RequestHost, ContentType).
        var httpLog = allLogs.SingleOrDefault(l =>
            l.CorrelationId == "corr-http-auth-01" &&
            l.StatusCode == 200 &&
            l.ElapsedMilliseconds.HasValue);
        Assert.NotNull(httpLog);
        Assert.Equal("GET", httpLog!.RequestMethod);
        Assert.Equal("/api/catalog/products", httpLog.RequestPath);
        Assert.Equal("user-http-99", httpLog.UserId);
        Assert.False(string.IsNullOrWhiteSpace(httpLog.TraceId));
        Assert.True(httpLog.ElapsedMilliseconds >= 0);
        Assert.False(string.IsNullOrWhiteSpace(httpLog.Properties));
        using (var httpPropsDoc = JsonDocument.Parse(httpLog.Properties!))
        {
            var props = httpPropsDoc.RootElement.GetProperty("Properties");
            Assert.Equal("Products", props.GetProperty("ControllerName").GetString());
            Assert.Equal("Browse", props.GetProperty("ActionName").GetString());
            Assert.False(string.IsNullOrWhiteSpace(props.GetProperty("EndpointName").GetString()));
            Assert.Equal("http", props.GetProperty("RequestScheme").GetString());
            Assert.False(string.IsNullOrWhiteSpace(props.GetProperty("RequestHost").GetString()));
            Assert.Contains("application/json", props.GetProperty("ContentType").GetString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        }

        // Verify health endpoint request was downgraded to Debug with EndpointName.
        var healthLog = allLogs.SingleOrDefault(l =>
            l.CorrelationId == "corr-health-01" &&
            l.StatusCode == 200 &&
            l.ElapsedMilliseconds.HasValue);
        Assert.NotNull(healthLog);
        Assert.Equal("Debug", healthLog!.Level);

        // Verify unhandled exception was logged ONCE (not duplicated!) with full stack trace, inner exception,
        // endpoint metadata, userId, and inline secret redacted from the Exception column.
        var exceptionLogs = allLogs.Where(l =>
            l.CorrelationId == exceptionCorrelationId &&
            !string.IsNullOrWhiteSpace(l.Exception)).ToList();
        var singleExceptionLog = Assert.Single(exceptionLogs);
        Assert.Equal("Error", singleExceptionLog.Level);
        Assert.Contains("Simulated unhandled catalog failure", singleExceptionLog.Exception);
        Assert.Contains("Root cause inner exception", singleExceptionLog.Exception);
        Assert.DoesNotContain("SecretDbPassword987", singleExceptionLog.Exception);
        Assert.Contains(SensitiveDataMasker.RedactedValue, singleExceptionLog.Exception);
        Assert.Equal("user-http-99", singleExceptionLog.UserId);
        Assert.Equal("GET", singleExceptionLog.RequestMethod);
        Assert.Equal("/api/catalog/products", singleExceptionLog.RequestPath);
        Assert.Equal(500, singleExceptionLog.StatusCode);
        using (var exPropsDoc = JsonDocument.Parse(singleExceptionLog.Properties!))
        {
            var props = exPropsDoc.RootElement.GetProperty("Properties");
            Assert.Equal("Products", props.GetProperty("ControllerName").GetString());
            Assert.Equal("Browse", props.GetProperty("ActionName").GetString());
        }

        // Verify startup log was flushed too.
        Assert.Contains(allLogs, l => (l.Message ?? string.Empty).Contains("NorthStar API host initialized", StringComparison.Ordinal));
    }

    [SqlServerFact]
    public async Task Log_retention_deletes_only_expired_logs_in_controlled_batches_and_preserves_recent_logs()
    {
        var fixture = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using (var loggingDb = CreateLoggingDbContext(fixture.ConnectionString))
        {
            await loggingDb.Database.MigrateAsync();

            var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
            // Insert 25 expired records (older than 30 days) and 8 recent records (within 30 days).
            for (var i = 0; i < 25; i++)
            {
                loggingDb.ApplicationLogs.Add(new ApplicationLog
                {
                    Timestamp = now.AddDays(-31 - i),
                    Level = "Information",
                    Message = $"Expired log #{i}",
                    CorrelationId = $"expired-{i}"
                });
            }

            for (var i = 0; i < 8; i++)
            {
                loggingDb.ApplicationLogs.Add(new ApplicationLog
                {
                    Timestamp = now.AddDays(-i),
                    Level = "Information",
                    Message = $"Recent log #{i}",
                    CorrelationId = $"recent-{i}"
                });
            }

            await loggingDb.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<LoggingDbContext>(options =>
            options.UseSqlServer(fixture.ConnectionString, LoggingDbContext.ConfigureSqlServer));
        services.AddSingleton<TimeProvider>(new FixedTimeProvider(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero)));
        services.AddSingleton<IOptions<LogRetentionOptions>>(Options.Create(new LogRetentionOptions
        {
            Enabled = true,
            RetentionDays = 30,
            BatchSize = 10, // Forces 3 batches (10 + 10 + 5) to verify batched deletion!
            MaxBatchesPerRun = 10,
            CommandTimeoutSeconds = 30
        }));
        services.AddSingleton<LogRetentionCleaner>();

        await using var provider = services.BuildServiceProvider();
        var cleaner = provider.GetRequiredService<LogRetentionCleaner>();

        var deleted = await cleaner.PurgeExpiredLogsAsync(CancellationToken.None);
        Assert.Equal(25, deleted);

        await using (var verifyDb = CreateLoggingDbContext(fixture.ConnectionString))
        {
            var remaining = await verifyDb.ApplicationLogs.AsNoTracking().ToListAsync();
            Assert.Equal(8, remaining.Count);
            Assert.All(remaining, row => Assert.StartsWith("recent-", row.CorrelationId));
        }
    }

    private static LoggingDbContext CreateLoggingDbContext(string connectionString) => new(
        new DbContextOptionsBuilder<LoggingDbContext>()
            .UseSqlServer(connectionString, LoggingDbContext.ConfigureSqlServer)
            .Options);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class ThrowingOnSpecificQuerySender : ISender
    {
        public bool ShouldThrow { get; set; }

        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (ShouldThrow)
                throw new InvalidOperationException(
                    "Simulated unhandled catalog failure password=SecretDbPassword987",
                    new ArgumentException("Root cause inner exception"));

            if (typeof(TResponse) == typeof(Result<PagedResult<ProductSummaryDto>>))
            {
                var empty = Result<PagedResult<ProductSummaryDto>>.Success(
                    new PagedResult<ProductSummaryDto>([], 1, 20, 0));
                return Task.FromResult((TResponse)(object)empty);
            }

            throw new NotSupportedException($"Unexpected request type {request.GetType().Name}.");
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            Task.CompletedTask;

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            Task.FromResult<object?>(null);

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class LoggingApiFactory(string connectionString, ISender sender) : WebApplicationFactory<Program>
    {
        private readonly string _jwtSecret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        internal HttpClient CreateAuthenticatedClient(string userId, IReadOnlyList<string> roles)
        {
            var client = CreateClient();
            var issuer = Services.GetRequiredService<IAccessTokenIssuer>();
            var token = issuer.Issue(userId, $"{userId}@example.test", roles);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
            return client;
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Catalog"] = connectionString,
                ["ConnectionStrings:Redis"] = "",
                ["Caching:Redis:Enabled"] = "false",
                ["Elasticsearch:Enabled"] = "false",
                ["Elasticsearch:AutoIndexOnStartup"] = "false",
                ["SemanticSearch:Enabled"] = "false",
                ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
                [HostDefaults.EnvironmentKey] = "Development"
            }));
            return base.CreateHost(builder);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Redis"] = "",
                ["Caching:Redis:Enabled"] = "false",
                ["Elasticsearch:Enabled"] = "false",
                ["Elasticsearch:AutoIndexOnStartup"] = "false",
                ["SemanticSearch:Enabled"] = "false",
                ["SemanticSearch:EnableBackgroundEmbeddingWorker"] = "false",
                ["Jwt:Issuer"] = "NorthStar.LogTest.Api",
                ["Jwt:Audience"] = "NorthStar.LogTest.Client",
                ["Jwt:SecretKey"] = _jwtSecret,
                ["Jwt:AccessTokenExpirationMinutes"] = "15",
                ["Serilog:MinimumLevel:Default"] = "Verbose",
                ["DatabaseLogging:Enabled"] = "true",
                ["DatabaseLogging:MinimumLevel"] = "Verbose",
                ["DatabaseLogging:BatchPostingLimit"] = "10",
                ["DatabaseLogging:BatchPeriodSeconds"] = "1",
                ["DatabaseLogging:EagerlyEmitFirstEvent"] = "true",
                ["LogRetention:Enabled"] = "false",
                ["Audit:EnableRetentionWorker"] = "false",
                ["Auth:EnforceLiveCustomerSuspension"] = "false",
                ["Payments:EnableBackgroundWorkers"] = "false",
                ["RefreshTokens:EnableCleanupWorker"] = "false",
                ["Inventory:EnableBackgroundWorkers"] = "false",
                ["Orders:EnableBackgroundWorkers"] = "false"
            }));
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<ISender>();
                services.AddSingleton(sender);
            });
        }
    }
}
