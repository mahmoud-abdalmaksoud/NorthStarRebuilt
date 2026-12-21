using Serilog.Core;
using Serilog.Events;

namespace NorthStarRebuilt.Logging.Security;

/// <summary>
/// Wraps any Serilog <see cref="ILogEventSink"/> (including composite <see cref="Logger"/> instances)
/// so every emitted <see cref="LogEvent.Exception"/> is scrubbed through <see cref="SensitiveDataMasker.SanitizeException"/>
/// before writing to Console, SQL Server, or external sinks — even when logged directly via <c>logger.LogError(ex, ...)</c>.
/// </summary>
public sealed class SanitizingLogEventSink(ILogEventSink inner) : ILogEventSink, IDisposable, IAsyncDisposable
{
    public void Emit(LogEvent logEvent)
    {
        if (logEvent.Exception is null)
        {
            Forward(logEvent);
            return;
        }

        var sanitizedException = SensitiveDataMasker.SanitizeException(logEvent.Exception);
        if (ReferenceEquals(sanitizedException, logEvent.Exception))
        {
            Forward(logEvent);
            return;
        }

        var sanitizedEvent = new LogEvent(
            logEvent.Timestamp,
            logEvent.Level,
            sanitizedException,
            logEvent.MessageTemplate,
            logEvent.Properties.Select(pair => new LogEventProperty(pair.Key, pair.Value)),
            logEvent.TraceId ?? default,
            logEvent.SpanId ?? default);

        Forward(sanitizedEvent);
    }

    private void Forward(LogEvent logEvent)
    {
        // Calling Serilog.ILogger.Write preserves MinimumLevel and Override filters on composite inner loggers.
        if (inner is Serilog.ILogger serilogLogger)
            serilogLogger.Write(logEvent);
        else
            inner.Emit(logEvent);
    }

    public void Dispose()
    {
        if (inner is IDisposable disposable)
            disposable.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (inner is IAsyncDisposable asyncDisposable)
            await asyncDisposable.DisposeAsync();
        else if (inner is IDisposable disposable)
            disposable.Dispose();
    }
}
