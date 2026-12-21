using System.Diagnostics;
using System.Text.RegularExpressions;
using NorthStar.Application.Common;
using NorthStarRebuilt.Logging.Enrichers;
using Serilog;
using Serilog.Context;

namespace NorthStarRebuilt.Logging.Middleware;

public sealed partial class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";
    public const string CorrelationIdItemKey = "NorthStar.CorrelationId";
    private const int MaxCorrelationIdLength = 128;

    public async Task InvokeAsync(HttpContext httpContext, CorrelationContext correlationContext)
    {
        var correlationId = ResolveCorrelationId(httpContext);
        var traceId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;

        httpContext.Items[CorrelationIdItemKey] = correlationId;
        httpContext.Response.Headers[HeaderName] = correlationId;
        httpContext.Response.OnStarting(() =>
        {
            httpContext.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        Activity.Current?.SetTag("correlation.id", correlationId);

        using var correlationScope = correlationContext.BeginScope(correlationId, traceId);
        using var logCorrelationScope = LogContext.PushProperty("CorrelationId", correlationId);
        using var logTraceScope = LogContext.PushProperty("TraceId", traceId);

        await next(httpContext);
    }

    public static string ResolveCorrelationId(HttpContext httpContext)
    {
        if (httpContext.Request.Headers.TryGetValue(HeaderName, out var values))
        {
            var candidate = values.FirstOrDefault()?.Trim();
            if (IsValidCorrelationId(candidate))
                return candidate!;
        }

        return Guid.NewGuid().ToString("N");
    }

    public static bool IsValidCorrelationId(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxCorrelationIdLength &&
        SafeCorrelationIdRegex().IsMatch(value);

    [GeneratedRegex(@"^[A-Za-z0-9._:/-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeCorrelationIdRegex();
}

/// <summary>
/// Captures the authenticated user's subject identifier after authentication runs and propagates it
/// into the scoped <see cref="CorrelationContext"/>, Serilog <see cref="LogContext"/>, and active <see cref="Activity"/>.
/// </summary>
public sealed class UserContextLoggingMiddleware(
    RequestDelegate next,
    ILogger<UserContextLoggingMiddleware> logger)
{
    public const string UserIdItemKey = "NorthStar.UserId";

    public async Task InvokeAsync(HttpContext httpContext, CorrelationContext correlationContext)
    {
        try
        {
            var userId = RequestContextEnricher.ExtractUserId(httpContext.User);
            if (!string.IsNullOrWhiteSpace(userId))
            {
                httpContext.Items[UserIdItemKey] = userId;
                correlationContext.SetUserId(userId);
                httpContext.RequestServices.GetService<IDiagnosticContext>()?.Set("UserId", userId);
                Activity.Current?.SetTag("enduser.id", userId);
                using (LogContext.PushProperty("UserId", userId))
                {
                    await next(httpContext);
                    return;
                }
            }

            await next(httpContext);
        }
        catch (OperationCanceledException) when (httpContext.RequestAborted.IsCancellationRequested)
        {
            logger.LogDebug(
                "Client aborted HTTP {RequestMethod} {RequestPath}. CorrelationId={CorrelationId}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                correlationContext.CorrelationId);

            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            }
        }
    }
}
