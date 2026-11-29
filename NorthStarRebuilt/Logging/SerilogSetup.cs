using System.Data;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Enrichers;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Security;
using Serilog;
using Serilog.Debugging;
using Serilog.Events;
using Serilog.Sinks.MSSqlServer;

namespace NorthStarRebuilt.Logging;

public static class SerilogSetup
{
    private static int _selfLogInitialized;

    public static void EnableSelfLog()
    {
        if (Interlocked.Exchange(ref _selfLogInitialized, 1) == 1) return;

        // Write internal Serilog/sink diagnostics strictly to stderr; never re-enter ILogger/Serilog.
        SelfLog.Enable(message =>
        {
            try
            {
                Console.Error.WriteLine($"[Serilog SelfLog] {message}");
            }
            catch
            {
                // Suppress stderr errors so logging diagnostics can never destabilize the process.
            }
        });
    }

    public static void ConfigureLogger(
        LoggerConfiguration loggerConfiguration,
        IConfiguration configuration,
        IHostEnvironment environment,
        IServiceProvider services)
    {
        EnableSelfLog();

        var dbOptions = configuration.GetSection(DatabaseLoggingOptions.SectionName).Get<DatabaseLoggingOptions>()
            ?? new DatabaseLoggingOptions();
        var applicationName = string.IsNullOrWhiteSpace(dbOptions.ApplicationName)
            ? environment.ApplicationName
            : dbOptions.ApplicationName;

        var httpContextAccessor = services.GetRequiredService<IHttpContextAccessor>();

        loggerConfiguration
            .ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .Enrich.WithMachineName()
            .Enrich.WithThreadId()
            .Enrich.With(new RequestContextEnricher(httpContextAccessor, applicationName, environment.EnvironmentName))
            .Enrich.With<SensitiveDataEnricher>()
            .Destructure.With<SensitiveDataDestructuringPolicy>();

        ConfigureDatabaseSink(loggerConfiguration, configuration, dbOptions);
    }

    public static ColumnOptions CreateSqlServerColumnOptions()
    {
        var columnOptions = new ColumnOptions();

        // Store additional structured properties as JSON in the Properties column instead of XML.
        columnOptions.Store.Remove(StandardColumn.Properties);
        columnOptions.Store.Add(StandardColumn.LogEvent);

        columnOptions.Id.DataType = SqlDbType.BigInt;
        columnOptions.TimeStamp.ColumnName = "Timestamp";
        columnOptions.TimeStamp.DataType = SqlDbType.DateTime2;
        columnOptions.TimeStamp.ConvertToUtc = true;

        columnOptions.Level.ColumnName = "Level";
        columnOptions.Level.DataLength = 32;

        columnOptions.Message.ColumnName = "Message";
        columnOptions.MessageTemplate.ColumnName = "MessageTemplate";
        columnOptions.Exception.ColumnName = "Exception";

        columnOptions.LogEvent.ColumnName = "Properties";
        columnOptions.LogEvent.ExcludeStandardColumns = true;
        columnOptions.LogEvent.ExcludeAdditionalProperties = true;

        columnOptions.AdditionalColumns =
        [
            new SqlColumn("SourceContext", SqlDbType.NVarChar, allowNull: true, dataLength: 256),
            new SqlColumn("Application", SqlDbType.NVarChar, allowNull: true, dataLength: 128),
            new SqlColumn("Environment", SqlDbType.NVarChar, allowNull: true, dataLength: 64),
            new SqlColumn("MachineName", SqlDbType.NVarChar, allowNull: true, dataLength: 128),
            new SqlColumn("ThreadId", SqlDbType.Int, allowNull: true),
            new SqlColumn("UserId", SqlDbType.NVarChar, allowNull: true, dataLength: 128),
            new SqlColumn("CorrelationId", SqlDbType.NVarChar, allowNull: true, dataLength: 128),
            new SqlColumn("TraceId", SqlDbType.NVarChar, allowNull: true, dataLength: 64),
            new SqlColumn("RequestPath", SqlDbType.NVarChar, allowNull: true, dataLength: 512),
            new SqlColumn("RequestMethod", SqlDbType.NVarChar, allowNull: true, dataLength: 16),
            new SqlColumn("StatusCode", SqlDbType.Int, allowNull: true),
            new SqlColumn("ElapsedMilliseconds", SqlDbType.Float, allowNull: true)
        ];

        return columnOptions;
    }

    public static MSSqlServerSinkOptions CreateSqlServerSinkOptions(DatabaseLoggingOptions options)
    {
        var batchLimit = Math.Clamp(options.BatchPostingLimit, 1, 1000);
        var batchPeriodSeconds = Math.Clamp(options.BatchPeriodSeconds, 1, 60);

        return new MSSqlServerSinkOptions
        {
            TableName = string.IsNullOrWhiteSpace(options.TableName) ? "ApplicationLogs" : options.TableName,
            SchemaName = string.IsNullOrWhiteSpace(options.SchemaName) ? "dbo" : options.SchemaName,
            AutoCreateSqlTable = false,
            AutoCreateSqlDatabase = false,
            BatchPostingLimit = batchLimit,
            BatchPeriod = TimeSpan.FromSeconds(batchPeriodSeconds),
            EagerlyEmitFirstEvent = options.EagerlyEmitFirstEvent,
            UseSqlBulkCopy = options.UseSqlBulkCopy
        };
    }

    public static void ConfigureRequestLogging(Serilog.AspNetCore.RequestLoggingOptions options)
    {
        options.MessageTemplate = "HTTP {RequestMethod} {RequestPath} responded {StatusCode} in {Elapsed:0.0000} ms";

        options.GetLevel = (httpContext, _, exception) =>
        {
            if (httpContext.Response.StatusCode == StatusCodes.Status499ClientClosedRequest ||
                (httpContext.RequestAborted.IsCancellationRequested && exception is OperationCanceledException))
                return LogEventLevel.Debug;

            if (exception is not null || httpContext.Response.StatusCode >= StatusCodes.Status500InternalServerError)
                return LogEventLevel.Error;

            if (httpContext.Response.StatusCode >= StatusCodes.Status400BadRequest)
                return LogEventLevel.Warning;

            var path = httpContext.Request.Path.Value;
            if (path is not null &&
                (path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) ||
                 path.Equals("/api/health", StringComparison.OrdinalIgnoreCase)))
            {
                return LogEventLevel.Debug;
            }

            return LogEventLevel.Information;
        };

        options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        {
            diagnosticContext.Set("RequestMethod", httpContext.Request.Method);
            diagnosticContext.Set("RequestPath", httpContext.Request.Path.Value ?? "/");
            diagnosticContext.Set("StatusCode", httpContext.Response.StatusCode);

            if (httpContext.Items.TryGetValue(CorrelationIdMiddleware.CorrelationIdItemKey, out var correlationObj) &&
                correlationObj is string correlationId &&
                !string.IsNullOrWhiteSpace(correlationId))
            {
                diagnosticContext.Set("CorrelationId", correlationId);
            }

            var traceId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
            if (!string.IsNullOrWhiteSpace(traceId))
            {
                diagnosticContext.Set("TraceId", traceId);
            }

            var userId = RequestContextEnricher.ExtractUserId(httpContext.User);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                diagnosticContext.Set("UserId", userId);
            }
        };
    }

    private static void ConfigureDatabaseSink(
        LoggerConfiguration loggerConfiguration,
        IConfiguration configuration,
        DatabaseLoggingOptions dbOptions)
    {
        if (!dbOptions.Enabled) return;

        var rawConnectionString = configuration.GetConnectionString("Catalog");
        if (string.IsNullOrWhiteSpace(rawConnectionString)) return;

        try
        {
            var builder = new SqlConnectionStringBuilder(rawConnectionString);
            if (string.IsNullOrWhiteSpace(builder.DataSource) || string.IsNullOrWhiteSpace(builder.InitialCatalog))
                return;

            if (dbOptions.ConnectTimeoutSeconds is > 0 and <= 120)
            {
                builder.ConnectTimeout = dbOptions.ConnectTimeoutSeconds.Value;
            }

            if (!Enum.TryParse<LogEventLevel>(dbOptions.MinimumLevel, ignoreCase: true, out var minLevel))
            {
                minLevel = LogEventLevel.Information;
            }

            var sinkOptions = CreateSqlServerSinkOptions(dbOptions);
            var columnOptions = CreateSqlServerColumnOptions();

            loggerConfiguration.WriteTo.MSSqlServer(
                connectionString: builder.ConnectionString,
                sinkOptions: sinkOptions,
                columnOptions: columnOptions,
                restrictedToMinimumLevel: minLevel);
        }
        catch (Exception ex)
        {
            SelfLog.WriteLine("Failed to configure SQL Server Serilog sink; falling back to Console logging. Error: {0}", ex.Message);
        }
    }
}
