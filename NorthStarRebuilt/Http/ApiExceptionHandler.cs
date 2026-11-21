using Microsoft.AspNetCore.Diagnostics;
using NorthStar.Api.Common;

namespace NorthStarRebuilt.Http;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.RequestAborted.IsCancellationRequested && exception is OperationCanceledException or IOException)
        {
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        logger.LogError(exception, "Unhandled API error. Trace identifier: {TraceId}", httpContext.TraceIdentifier);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(ApiHttpErrors.Create(httpContext, StatusCodes.Status500InternalServerError),
            options: null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        return true;
    }
}
