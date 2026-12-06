using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using NorthStar.Api.Common;

namespace NorthStarRebuilt.Security;

/// <summary>
/// Applies defensive HTTP security response headers via <see cref="HttpResponse.OnStarting"/>
/// without overriding explicit cache directives (such as public catalog [ResponseCache]) or breaking
/// Development Swagger/OpenAPI UI rendering. Also enforces Content-Length limits as defense-in-depth.
/// </summary>
public sealed class SecurityHeadersMiddleware(
    RequestDelegate next,
    IOptions<SecurityOptions> securityOptions,
    IHostEnvironment environment)
{
    private readonly SecurityHeadersOptions _options = securityOptions.Value.Headers;
    private readonly long _defaultMaxBodyBytes = Math.Clamp(
        securityOptions.Value.RequestLimits.MaxRequestBodySizeBytes,
        8 * 1024,
        30 * 1024 * 1024);

    public async Task InvokeAsync(HttpContext context)
    {
        if (_options.Enabled)
        {
            context.Response.OnStarting(() =>
            {
                var headers = context.Response.Headers;

                headers[HeaderNames.XContentTypeOptions] = "nosniff";
                headers[HeaderNames.XFrameOptions] = "DENY";

                if (!string.IsNullOrWhiteSpace(_options.ReferrerPolicy))
                    headers["Referrer-Policy"] = _options.ReferrerPolicy;

                if (!string.IsNullOrWhiteSpace(_options.PermissionsPolicy))
                    headers["Permissions-Policy"] = _options.PermissionsPolicy;

                var isDevDocs = environment.IsDevelopment() && IsDocumentationPath(context.Request.Path);
                if (!isDevDocs && !string.IsNullOrWhiteSpace(_options.ContentSecurityPolicy))
                    headers[HeaderNames.ContentSecurityPolicy] = _options.ContentSecurityPolicy;

                if (_options.DefaultNoStoreCacheControl && StringValues.IsNullOrEmpty(headers.CacheControl))
                    headers[HeaderNames.CacheControl] = "no-store";

                // Remove legacy server-disclosure headers if any upstream component added them.
                headers.Remove("X-Powered-By");
                headers.Remove("X-AspNet-Version");

                return Task.CompletedTask;
            });
        }

        // Defense-in-depth request size guard (also enforces limits on hosts without Kestrel's feature, e.g., TestServer).
        if (context.Request.ContentLength is { } contentLength && contentLength > _defaultMaxBodyBytes)
        {
            context.Response.StatusCode = StatusCodes.Status413PayloadTooLarge;
            await context.Response.WriteAsJsonAsync(
                ApiHttpErrors.Create(context, StatusCodes.Status413PayloadTooLarge),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
            return;
        }

        await next(context);
    }

    private static bool IsDocumentationPath(PathString path) =>
        path.StartsWithSegments("/swagger", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWithSegments("/openapi", StringComparison.OrdinalIgnoreCase);
}
