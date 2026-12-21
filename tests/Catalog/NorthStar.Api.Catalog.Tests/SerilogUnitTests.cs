using System.Data;
using System.Net;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Enrichers;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Security;
using Serilog;
using Serilog.AspNetCore;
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
            QueueLimit = 5_000,
            RetryTimeLimitSeconds = 45,
            EagerlyEmitFirstEvent = true
        };

        var sinkOptions = SerilogSetup.CreateSqlServerSinkOptions(dbOptions);
        Assert.Equal("ApplicationLogs", sinkOptions.TableName);
        Assert.Equal("dbo", sinkOptions.SchemaName);
        Assert.False(sinkOptions.AutoCreateSqlTable);
        Assert.False(sinkOptions.AutoCreateSqlDatabase);
        Assert.Equal(75, sinkOptions.BatchPostingLimit);
        Assert.Equal(TimeSpan.FromSeconds(3), sinkOptions.BatchPeriod);
        Assert.True(sinkOptions.UseSqlBulkCopy);

        var batchingOptions = SerilogSetup.CreateSqlServerBatchingOptions(dbOptions);
        Assert.Equal(75, batchingOptions.BatchSizeLimit);
        Assert.Equal(TimeSpan.FromSeconds(3), batchingOptions.BufferingTimeLimit);
        Assert.Equal(5_000, batchingOptions.QueueLimit);
        Assert.Equal(TimeSpan.FromSeconds(45), batchingOptions.RetryTimeLimit);
        Assert.True(batchingOptions.EagerlyEmitFirstEvent);

        // Verify extreme configuration values are safely clamped.
        var clamped = SerilogSetup.CreateSqlServerBatchingOptions(new DatabaseLoggingOptions
        {
            BatchPostingLimit = 99_999,
            BatchPeriodSeconds = 0,
            QueueLimit = 10,
            RetryTimeLimitSeconds = 1_000
        });
        Assert.Equal(1000, clamped.BatchSizeLimit);
        Assert.Equal(TimeSpan.FromSeconds(1), clamped.BufferingTimeLimit);
        Assert.Equal(100, clamped.QueueLimit);
        Assert.Equal(TimeSpan.FromSeconds(300), clamped.RetryTimeLimit);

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

    [Fact]
    public void Sensitive_data_masking_covers_nested_objects_collections_query_strings_emails_and_exceptions()
    {
        var sink = new InMemoryLogEventSink();
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.With<SensitiveDataEnricher>()
            .Destructure.With<SensitiveDataDestructuringPolicy>()
            .WriteTo.Sink(sink)
            .CreateLogger();

        var nestedOrder = new
        {
            OrderId = "ORD-NESTED-1",
            Payment = new
            {
                Provider = "simulated",
                CardNumber = "4532-0151-1283-0366",
                Cvv = "991",
                WebhookSecret = "whsec_live_supersecret"
            },
            Attempts = new[]
            {
                new { Attempt = 1, ApiKey = "sk_nested_111", Status = "Failed" },
                new { Attempt = 2, ApiKey = "sk_nested_222", Status = "Succeeded" }
            }
        };

        logger.Information("Nested checkout {@Order} url={Url}",
            nestedOrder,
            "https://api.northstar.test/callback?page=2&access_token=tok_secret_99&sort=asc");

        var logEvent = Assert.Single(sink.Events);
        var rendered = logEvent.RenderMessage();
        Assert.Contains("ORD-NESTED-1", rendered, StringComparison.Ordinal);
        Assert.Contains("page=2", rendered, StringComparison.Ordinal);
        Assert.Contains("sort=asc", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("4532-0151-1283-0366", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("991", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("whsec_live_supersecret", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_nested_111", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("sk_nested_222", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("tok_secret_99", rendered, StringComparison.Ordinal);

        Assert.Equal("a***@example.com", LogDataMasker.MaskEmail("alice@example.com"));
        Assert.Equal("*@b.com", LogDataMasker.MaskEmail("a@b.com"));
        Assert.Equal(LogDataMasker.RedactedValue, LogDataMasker.MaskEmail("   "));

        var safeException = new InvalidOperationException("Order total mismatch");
        Assert.Same(safeException, SensitiveDataMasker.SanitizeException(safeException));

        var jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiJ1c2VyLTQ1NiJ9.dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        var leakyException = new InvalidOperationException(
            $"Gateway failed with Authorization: Bearer {jwt}",
            new ArgumentException("Rejected password=UltraSecretPassword99"));
        var sanitized = SensitiveDataMasker.SanitizeException(leakyException);

        Assert.NotSame(leakyException, sanitized);
        var sanitizedText = sanitized.ToString();
        Assert.Contains("System.InvalidOperationException", sanitizedText, StringComparison.Ordinal);
        Assert.Contains("System.ArgumentException", sanitizedText, StringComparison.Ordinal);
        Assert.Contains(SensitiveDataMasker.RedactedValue, sanitizedText, StringComparison.Ordinal);
        Assert.DoesNotContain(jwt, sanitizedText, StringComparison.Ordinal);
        Assert.DoesNotContain("UltraSecretPassword99", sanitizedText, StringComparison.Ordinal);
    }

    [Fact]
    public void Request_logging_levels_and_endpoint_metadata_extraction_cover_mvc_and_minimal_endpoints()
    {
        var options = new RequestLoggingOptions();
        SerilogSetup.ConfigureRequestLogging(options);

        HttpContext MakeContext(string path, int statusCode)
        {
            var ctx = new DefaultHttpContext();
            ctx.Request.Path = path;
            ctx.Response.StatusCode = statusCode;
            return ctx;
        }

        Assert.Equal(LogEventLevel.Information, options.GetLevel(MakeContext("/api/catalog/products", 200), 12.5, null));
        Assert.Equal(LogEventLevel.Warning, options.GetLevel(MakeContext("/api/catalog/products", 404), 5.0, null));
        Assert.Equal(LogEventLevel.Error, options.GetLevel(MakeContext("/api/catalog/products", 500), 8.0, null));
        Assert.Equal(LogEventLevel.Error, options.GetLevel(MakeContext("/api/catalog/products", 200), 8.0, new InvalidOperationException()));
        Assert.Equal(LogEventLevel.Debug, options.GetLevel(MakeContext("/api/catalog/products", 499), 3.0, null));
        Assert.Equal(LogEventLevel.Debug, options.GetLevel(MakeContext("/health/live", 200), 1.0, null));
        Assert.Equal(LogEventLevel.Debug, options.GetLevel(MakeContext("/api/health", 200), 1.0, null));

        var mvcContext = new DefaultHttpContext();
        mvcContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new ControllerActionDescriptor
            {
                ControllerName = "Orders",
                ActionName = "Place"
            }),
            "NorthStar.Api.Orders.Controllers.OrdersController.Place"));

        var mvcMeta = SerilogSetup.ExtractEndpointMetadata(mvcContext);
        Assert.Equal("NorthStar.Api.Orders.Controllers.OrdersController.Place", mvcMeta.EndpointName);
        Assert.Equal("Orders", mvcMeta.ControllerName);
        Assert.Equal("Place", mvcMeta.ActionName);

        var minimalContext = new DefaultHttpContext();
        minimalContext.SetEndpoint(new Endpoint(
            _ => Task.CompletedTask,
            new EndpointMetadataCollection(new EndpointNameMetadata("HealthLive")),
            "HTTP: GET /health/live"));

        var minimalMeta = SerilogSetup.ExtractEndpointMetadata(minimalContext);
        Assert.Equal("HealthLive", minimalMeta.EndpointName);
        Assert.Null(minimalMeta.ControllerName);
        Assert.Null(minimalMeta.ActionName);
    }

    [Fact]
    public async Task ValidationBehavior_logs_debug_metadata_without_raw_input_values()
    {
        var logger = new RecordingLogger<ValidationBehavior<SampleValidatedRequest, Result<string>>>();
        var behavior = new ValidationBehavior<SampleValidatedRequest, Result<string>>(
            [new SampleValidatedRequestValidator()],
            logger);

        var result = await behavior.Handle(
            new SampleValidatedRequest("SuperSecretRawInput!999"),
            _ => Task.FromResult(Result<string>.Success("ok")),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Debug, entry.Level);
        Assert.Contains("SampleValidatedRequest", entry.Message, StringComparison.Ordinal);
        Assert.Contains("sample.validation", entry.Message, StringComparison.Ordinal);
        Assert.Contains("SecretField", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SuperSecretRawInput!999", entry.Message, StringComparison.Ordinal);
    }

    private sealed record SampleValidatedRequest(string SecretField) : IValidatedRequest
    {
        public string ValidationErrorCode => "sample.validation";
    }

    private sealed class SampleValidatedRequestValidator : AbstractValidator<SampleValidatedRequest>
    {
        public SampleValidatedRequestValidator() =>
            RuleFor(x => x.SecretField).MaximumLength(5);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class InMemoryLogEventSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
