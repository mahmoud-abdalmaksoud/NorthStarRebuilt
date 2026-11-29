using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using NorthStar.Api.Common;
using NorthStarRebuilt.Logging.Enrichers;
using NorthStarRebuilt.Logging.Middleware;

namespace NorthStarRebuilt.Http;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.RequestAborted.IsCancellationRequested && exception is OperationCanceledException or IOException)
        {
            logger.LogDebug(
                "Client aborted HTTP {RequestMethod} {RequestPath}. CorrelationId={CorrelationId}",
                httpContext.Request.Method,
                httpContext.Request.Path.Value,
                GetCorrelationId(httpContext));
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        var correlationId = GetCorrelationId(httpContext);
        var traceId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        var userId = RequestContextEnricher.ExtractUserId(httpContext.User);
        var exceptionType = exception.GetType().FullName ?? exception.GetType().Name;

        logger.LogError(
            exception,
            "Unhandled {ExceptionType} during HTTP {RequestMethod} {RequestPath}. StatusCode={StatusCode}, CorrelationId={CorrelationId}, TraceId={TraceId}, UserId={UserId}",
            exceptionType,
            httpContext.Request.Method,
            httpContext.Request.Path.Value,
            StatusCodes.Status500InternalServerError,
            correlationId,
            traceId,
            userId);

        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(
            ApiHttpErrors.Create(httpContext, StatusCodes.Status500InternalServerError),
            options: null,
            contentType: "application/problem+json",
            cancellationToken: cancellationToken);
        return true;
    }

    private static string? GetCorrelationId(HttpContext httpContext) =>
        httpContext.Items.TryGetValue(CorrelationIdMiddleware.CorrelationIdItemKey, out var value)
            ? value as string
            : null;
}
