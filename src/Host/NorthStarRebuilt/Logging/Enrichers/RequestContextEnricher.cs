using System.Diagnostics;
using System.Security.Claims;
using NorthStar.Api.Common;
using NorthStar.Application.Common;
using Serilog.Core;
using Serilog.Events;

namespace NorthStarRebuilt.Logging.Enrichers;

/// <summary>
/// Enriches every log event with application metadata, distributed trace ID, correlation ID,
/// authenticated user ID, HTTP request metadata, and normalized elapsed duration.
/// </summary>
public sealed class RequestContextEnricher(
    IHttpContextAccessor httpContextAccessor,
    string applicationName,
    string environmentName) : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("Application", applicationName));
        logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("Environment", environmentName));

        var httpContext = httpContextAccessor.HttpContext;

        var correlationId = CorrelationContext.CurrentCorrelationId
            ?? (httpContext?.Items.TryGetValue(Middleware.CorrelationIdMiddleware.CorrelationIdItemKey, out var item) == true
                ? item as string
                : null);

        if (!string.IsNullOrWhiteSpace(correlationId))
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("CorrelationId", correlationId));
        }

        var traceId = logEvent.TraceId?.ToString()
            ?? Activity.Current?.TraceId.ToString()
            ?? CorrelationContext.CurrentTraceId
            ?? httpContext?.TraceIdentifier;

        if (!string.IsNullOrWhiteSpace(traceId))
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("TraceId", traceId));
        }

        var userId = CorrelationContext.CurrentUserId
            ?? ExtractUserId(httpContext?.User)
            ?? (httpContext?.Items.TryGetValue(Middleware.UserContextLoggingMiddleware.UserIdItemKey, out var userItem) == true
                ? userItem as string
                : null);
        if (!string.IsNullOrWhiteSpace(userId))
        {
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("UserId", userId));
        }

        if (httpContext is not null)
        {
            if (httpContext.Request.Path.HasValue)
            {
                logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("RequestPath", httpContext.Request.Path.Value));
            }

            if (!string.IsNullOrWhiteSpace(httpContext.Request.Method))
            {
                logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("RequestMethod", httpContext.Request.Method));
            }
        }

        if (!logEvent.Properties.ContainsKey("ElapsedMilliseconds") &&
            logEvent.Properties.TryGetValue("Elapsed", out var elapsedValue))
        {
            logEvent.AddPropertyIfAbsent(new LogEventProperty("ElapsedMilliseconds", elapsedValue));
        }
    }

    internal static string? ExtractUserId(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true) return null;

        var id = principal.FindFirstValue(AuthPolicies.SubjectClaim)
            ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
        return string.IsNullOrWhiteSpace(id) ? null : id;
    }
}
