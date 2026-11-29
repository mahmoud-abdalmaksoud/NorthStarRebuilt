using System.Data;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Enrichers;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class SerilogUnitTests
{
    [Fact]
    public void SqlServer_column_and_sink_options_match_migration_schema_and_disable_auto_create()
    {
        var dbOptions = new DatabaseLoggingOptions
        {
            BatchPostingLimit = 75,
            BatchPeriodSeconds = 3,
            EagerlyEmitFirstEvent = true
        };

        var sinkOptions = SerilogSetup.CreateSqlServerSinkOptions(dbOptions);
        Assert.Equal("ApplicationLogs", sinkOptions.TableName);
        Assert.Equal("dbo", sinkOptions.SchemaName);
        Assert.False(sinkOptions.AutoCreateSqlTable);
        Assert.False(sinkOptions.AutoCreateSqlDatabase);
        Assert.Equal(75, sinkOptions.BatchPostingLimit);
        Assert.Equal(TimeSpan.FromSeconds(3), sinkOptions.BatchPeriod);
        Assert.False(sinkOptions.UseSqlBulkCopy);

        var columns = SerilogSetup.CreateSqlServerColumnOptions();
        Assert.DoesNotContain(StandardColumn.Properties, columns.Store);
        Assert.Contains(StandardColumn.LogEvent, columns.Store);
        Assert.Equal("Properties", columns.LogEvent.ColumnName);
        Assert.True(columns.LogEvent.ExcludeStandardColumns);
        Assert.True(columns.LogEvent.ExcludeAdditionalProperties);
        Assert.Equal(SqlDbType.BigInt, columns.Id.DataType);
        Assert.Equal("Timestamp", columns.TimeStamp.ColumnName);
        Assert.Equal(SqlDbType.DateTime2, columns.TimeStamp.DataType);
        Assert.True(columns.TimeStamp.ConvertToUtc);
        Assert.Equal(32, columns.Level.DataLength);

        var additionalNames = columns.AdditionalColumns.Select(c => c.ColumnName).ToHashSet(StringComparer.Ordinal);
        foreach (var expected in new[]
                 {
                     "SourceContext", "Application", "Environment", "MachineName",
                     "ThreadId", "UserId", "CorrelationId", "TraceId",
                     "RequestPath", "RequestMethod", "StatusCode", "ElapsedMilliseconds"
                 })
        {
            Assert.Contains(expected, additionalNames);
        }
    }

    [Fact]
    public void Sensitive_data_enricher_and_destructuring_policy_mask_secrets_and_preserve_safe_fields()
    {
        var sink = new InMemoryLogEventSink();
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.With<SensitiveDataEnricher>()
            .Destructure.With<SensitiveDataDestructuringPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJ1c2VyLTEyMyJ9.dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        var payload = new
        {
            OrderId = "ORD-1001",
            CompanyName = "NorthStar Apparel",
            SpanId = "abc1234567890def",
            Password = "SuperSecretPassword!123",
            AccessToken = jwt,
            RefreshToken = "rt_live_987654321",
            ApiKey = "sk_live_secret_api_key",
            CardNumber = "4532-0151-1283-0366",
            Cvv = "842"
        };

        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {jwt}",
            ["X-Correlation-Id"] = "corr-safe-123"
        };

        logger.Information("Processing request {@Payload} with headers {@Headers} and inline {Note}",
            payload,
            headers,
            $"Authorization: Bearer {jwt}; card=4532 0151 1283 0366; pwd=MyInlinePassword1");

        var logEvent = Assert.Single(sink.Events);
        var rendered = logEvent.RenderMessage();

        Assert.DoesNotContain("SuperSecretPassword!123", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain(jwt, rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("rt_live_987654321", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_live_secret_api_key", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("4532-0151-1283-0366", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("4532 0151 1283 0366", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("842", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("MyInlinePassword1", rendered, StringComparison.Ordinal);

        Assert.Contains("ORD-1001", rendered, StringComparison.Ordinal);
        Assert.Contains("NorthStar Apparel", rendered, StringComparison.Ordinal);
        Assert.Contains("abc1234567890def", rendered, StringComparison.Ordinal);
        Assert.Contains("corr-safe-123", rendered, StringComparison.Ordinal);
        Assert.Contains(SensitiveDataMasker.RedactedValue, rendered, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Correlation_context_propagates_across_async_operations_and_validates_headers()
    {
        var httpWithValidHeader = new DefaultHttpContext();
        httpWithValidHeader.Request.Headers[CorrelationIdMiddleware.HeaderName] = "req-trace-42.alpha";
        Assert.Equal("req-trace-42.alpha", CorrelationIdMiddleware.ResolveCorrelationId(httpWithValidHeader));

        var httpWithUnsafeHeader = new DefaultHttpContext();
        httpWithUnsafeHeader.Request.Headers[CorrelationIdMiddleware.HeaderName] = "bad\r\ninjected-header";
        var regenerated = CorrelationIdMiddleware.ResolveCorrelationId(httpWithUnsafeHeader);
        Assert.NotEqual("bad\r\ninjected-header", regenerated);
        Assert.True(CorrelationIdMiddleware.IsValidCorrelationId(regenerated));

        var context = new CorrelationContext();
        using (context.BeginScope("corr-async-001", "trace-async-001", "user-42"))
        {
            var observedFromTask = await Task.Run(async () =>
            {
                await Task.Yield();
                return (CorrelationContext.CurrentCorrelationId, CorrelationContext.CurrentTraceId, CorrelationContext.CurrentUserId);
            });

            Assert.Equal(("corr-async-001", "trace-async-001", "user-42"), observedFromTask);
            Assert.Equal("corr-async-001", context.CorrelationId);
            Assert.Equal("trace-async-001", context.TraceId);
            Assert.Equal("user-42", context.UserId);
        }

        Assert.Null(CorrelationContext.CurrentCorrelationId);
    }

    [Fact]
    public async Task Unreachable_database_sink_does_not_crash_application_and_returns_correlation_header()
    {
        var sender = new RecordingSender();
        await using var factory = new CatalogApiFactory(
            connectionString: "Server=127.0.0.1,1;Database=UnreachableLoggingDb;Integrated Security=True;Connect Timeout=1;TrustServerCertificate=True",
            sender: sender,
            environment: "Production");

        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "corr-resilience-test-01");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var values));
        Assert.Equal("corr-resilience-test-01", Assert.Single(values));
    }

    [Fact]
    public void LogRetentionOptions_validates_boundaries()
    {
        Assert.True(new LogRetentionOptions().IsValid());
        Assert.False(new LogRetentionOptions { RetentionDays = 0 }.IsValid());
        Assert.False(new LogRetentionOptions { CleanupIntervalMinutes = 0 }.IsValid());
        Assert.False(new LogRetentionOptions { BatchSize = 5 }.IsValid());
        Assert.False(new LogRetentionOptions { MaxBatchesPerRun = 0 }.IsValid());
    }

    private sealed class InMemoryLogEventSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
