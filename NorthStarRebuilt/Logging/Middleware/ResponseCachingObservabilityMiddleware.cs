using Microsoft.AspNetCore.ResponseCaching;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;

namespace NorthStarRebuilt.Logging.Middleware;

/// <summary>
/// Standardized response cache outcomes recorded per HTTP request for structured observability.
/// </summary>
public static class ResponseCacheStatuses
{
    public const string Hit = "HIT";
    public const string Miss = "MISS";
    public const string Bypass = "BYPASS";
    public const string NotCacheable = "NOT_CACHEABLE";
}

/// <summary>
/// Finalized response caching outcome attached to <see cref="HttpContext.Items"/> for the current request.
/// </summary>
public sealed record ResponseCacheObservation(string Status, string Reason);

/// <summary>
/// Lightweight pipeline instrumentation that wraps <see cref="ResponseCachingExtensions.UseResponseCaching"/>
/// to deterministically detect cache hits (downstream pipeline short-circuit) and accurately classify
/// cache misses, bypasses, and non-cacheable responses without altering caching behavior or buffering bodies.
/// </summary>
public static class ResponseCachingObservabilityExtensions
{
    internal const string StateItemKey = "NorthStar.ResponseCache.State";
    public const string ObservationItemKey = "NorthStar.ResponseCache.Observation";

    /// <summary>
    /// Registers <see cref="ResponseCachingExtensions.UseResponseCaching"/> with before/after observability probes
    /// so Serilog request logging can accurately report <c>CacheStatus</c> and <c>CacheReason</c>.
    /// </summary>
    public static IApplicationBuilder UseResponseCachingWithObservability(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var maxBodySize = app.ApplicationServices
            .GetService<IOptions<ResponseCachingOptions>>()?.Value.MaximumBodySize
            ?? (64L * 1024 * 1024);

        // Outer probe (immediately BEFORE ResponseCachingMiddleware):
        // initializes per-request state, evaluates request-side eligibility, and finalizes CacheStatus once
        // ResponseCachingMiddleware completes. Does not touch request/response streams or headers.
        app.Use(async (context, next) =>
        {
            var state = new ResponseCacheState
            {
                BypassReason = EvaluateRequestBypassReason(context.Request)
            };
            context.Items[StateItemKey] = state;

            var exceptionThrown = false;
            try
            {
                await next(context);
            }
            catch
            {
                exceptionThrown = true;
                throw;
            }
            finally
            {
                context.Items[ObservationItemKey] = ClassifyOutcome(context, state, exceptionThrown, maxBodySize);
            }
        });

        // Built-in ASP.NET Core Response Caching Middleware (completely unmodified).
        app.UseResponseCaching();

        // Inner probe (immediately AFTER ResponseCachingMiddleware):
        // executes ONLY when ResponseCachingMiddleware did NOT short-circuit to serve a cached response.
        app.Use((context, next) =>
        {
            if (context.Items.TryGetValue(StateItemKey, out var value) && value is ResponseCacheState state)
            {
                state.DownstreamExecuted = true;
            }

            return next(context);
        });

        return app;
    }

    /// <summary>
    /// Retrieves the finalized <see cref="ResponseCacheObservation"/> for the current request.
    /// If the request terminated before reaching <see cref="ResponseCachingExtensions.UseResponseCaching"/>
    /// (for example due to authentication, authorization, CORS preflight, or rate limiting), returns <c>BYPASS</c>.
    /// </summary>
    public static ResponseCacheObservation GetObservation(HttpContext httpContext)
    {
        if (httpContext.Items.TryGetValue(ObservationItemKey, out var existing) &&
            existing is ResponseCacheObservation observation)
        {
            return observation;
        }

        // Request short-circuited in upstream middleware before reaching ResponseCachingMiddleware.
        var reason = httpContext.Response.StatusCode switch
        {
            StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden => "authorization_rejected",
            StatusCodes.Status429TooManyRequests => "rate_limited",
            _ => "before_cache_middleware"
        };

        return new ResponseCacheObservation(ResponseCacheStatuses.Bypass, reason);
    }

    /// <summary>
    /// Evaluates request-side eligibility mirroring ASP.NET Core's ResponseCachingPolicyProvider
    /// (RFC 7234 request caching rules).
    /// </summary>
    private static string? EvaluateRequestBypassReason(HttpRequest request)
    {
        if (!HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method))
        {
            return "method_not_cacheable";
        }

        if (!StringValues.IsNullOrEmpty(request.Headers.Authorization))
        {
            return "authorization_header";
        }

        var cacheControl = request.GetTypedHeaders().CacheControl;
        if (cacheControl is not null)
        {
            if (cacheControl.NoCache)
            {
                return "request_no_cache";
            }

            if (cacheControl.NoStore)
            {
                return "request_no_store";
            }

            if (cacheControl.MaxAge == TimeSpan.Zero)
            {
                return "request_max_age_zero";
            }
        }
        else if (ContainsToken(request.Headers.Pragma, "no-cache"))
        {
            return "request_pragma_no_cache";
        }

        return null;
    }

    private static ResponseCacheObservation ClassifyOutcome(
        HttpContext context,
        ResponseCacheState state,
        bool exceptionThrown,
        long maxBodySize)
    {
        // 1. ResponseCachingMiddleware short-circuited the pipeline (inner probe never ran).
        if (!state.DownstreamExecuted)
        {
            if (exceptionThrown)
            {
                return new ResponseCacheObservation(ResponseCacheStatuses.Bypass, "cache_middleware_exception");
            }

            return context.Response.StatusCode switch
            {
                StatusCodes.Status504GatewayTimeout =>
                    new ResponseCacheObservation(ResponseCacheStatuses.Miss, "only_if_cached_miss"),
                StatusCodes.Status304NotModified =>
                    new ResponseCacheObservation(ResponseCacheStatuses.Hit, "served_not_modified_from_cache"),
                StatusCodes.Status200OK =>
                    new ResponseCacheObservation(ResponseCacheStatuses.Hit, "served_from_cache"),
                _ =>
                    new ResponseCacheObservation(ResponseCacheStatuses.Bypass, "short_circuited_without_cache")
            };
        }

        // 2. Downstream executed and the request itself was not eligible for caching / bypassed by client directives.
        if (state.BypassReason is not null)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.Bypass, state.BypassReason);
        }

        // 3. Request was cache-eligible and missed the cache; evaluate whether the generated response was cacheable.
        if (exceptionThrown)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "unhandled_exception");
        }

        var response = context.Response;
        if (response.StatusCode != StatusCodes.Status200OK)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "status_code_not_200");
        }

        if (!StringValues.IsNullOrEmpty(response.Headers.SetCookie))
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_set_cookie");
        }

        if (ContainsToken(response.Headers.Vary, "*"))
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_vary_star");
        }

        var responseCacheControl = response.GetTypedHeaders().CacheControl;
        if (responseCacheControl is null)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_missing_cache_control");
        }

        if (responseCacheControl.NoStore)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_no_store");
        }

        if (responseCacheControl.Private)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_private");
        }

        if (responseCacheControl.NoCache)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_no_cache");
        }

        if (!responseCacheControl.Public)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_not_public");
        }

        if (response.ContentLength.HasValue && response.ContentLength.Value > maxBodySize)
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_exceeds_max_body_size");
        }

        if (responseCacheControl.MaxAge.HasValue &&
            responseCacheControl.MaxAge.Value <= TimeSpan.Zero &&
            (!responseCacheControl.SharedMaxAge.HasValue || responseCacheControl.SharedMaxAge.Value <= TimeSpan.Zero))
        {
            return new ResponseCacheObservation(ResponseCacheStatuses.NotCacheable, "response_zero_max_age");
        }

        return new ResponseCacheObservation(ResponseCacheStatuses.Miss, "cache_miss_stored");
    }

    private static bool ContainsToken(StringValues headerValues, string token)
    {
        foreach (var raw in headerValues)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            foreach (var segment in raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(segment, token, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private sealed class ResponseCacheState
    {
        public string? BypassReason { get; init; }
        public bool DownstreamExecuted { get; set; }
    }
}
