using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using NorthStar.Api.Common;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Enrichers;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Logging.Security;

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
        var userId = RequestContextEnricher.ExtractUserId(httpContext.User)
            ?? (httpContext.Items.TryGetValue(UserContextLoggingMiddleware.UserIdItemKey, out var userObj)
                ? userObj as string
                : null);
        var exceptionType = exception.GetType().FullName ?? exception.GetType().Name;
        var (endpointName, controllerName, actionName) = SerilogSetup.ExtractEndpointMetadata(httpContext);
        var safeException = SensitiveDataMasker.SanitizeException(exception);

        logger.LogError(
            safeException,
            "Unhandled {ExceptionType} during HTTP {RequestMethod} {RequestPath} ({ControllerName}/{ActionName}, Endpoint={EndpointName}). StatusCode={StatusCode}, CorrelationId={CorrelationId}, TraceId={TraceId}, UserId={UserId}",
            exceptionType,
            httpContext.Request.Method,
            httpContext.Request.Path.Value,
            controllerName,
            actionName,
            endpointName,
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
