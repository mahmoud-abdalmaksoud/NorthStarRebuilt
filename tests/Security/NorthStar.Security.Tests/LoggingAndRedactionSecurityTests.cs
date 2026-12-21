using NorthStarRebuilt.Logging.Security;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace NorthStar.Security.Tests;

public sealed class LoggingAndRedactionSecurityTests
{
    [Fact]
    public void SanitizingLogEventSink_scrubs_secrets_inside_directly_logged_exceptions()
    {
        var capture = new CapturingSink();
        using var logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.With<SensitiveDataEnricher>()
            .WriteTo.Sink(new SanitizingLogEventSink(capture))
            .CreateLogger();

        var leakyException = new InvalidOperationException(
            "Stripe call failed with rk_live_1234567890abcdef and Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiJ1c2VyMSJ9.signature123 and password=\"my secret pass\"");

        logger.Error(leakyException, "External integration failed.");

        var logEvent = Assert.Single(capture.Events);
        Assert.NotNull(logEvent.Exception);
        var renderedException = logEvent.Exception!.ToString();

        Assert.DoesNotContain("rk_live_1234567890abcdef", renderedException);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", renderedException);
        Assert.DoesNotContain("my secret pass", renderedException);
        Assert.Contains(SensitiveDataMasker.RedactedValue, renderedException);
    }

    private sealed class CapturingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }
}
