using Microsoft.AspNetCore.Diagnostics;
using NorthStar.Api.Catalog.Http;

namespace NorthStarRebuilt.Http;

public sealed class CatalogExceptionHandler(ILogger<CatalogExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (httpContext.RequestAborted.IsCancellationRequested && exception is OperationCanceledException or IOException)
        {
            httpContext.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            return true;
        }

        logger.LogError(exception, "Unhandled Catalog HTTP error. Trace identifier: {TraceId}", httpContext.TraceIdentifier);
        httpContext.Response.StatusCode = StatusCodes.Status500InternalServerError;
        await httpContext.Response.WriteAsJsonAsync(CatalogHttpErrors.Create(httpContext, StatusCodes.Status500InternalServerError),
            options: null, contentType: "application/problem+json", cancellationToken: cancellationToken);
        return true;
    }
}
