using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NorthStar.Api.Common;

namespace NorthStarRebuilt.HealthChecks;

internal static class DependencyInjection
{
    internal const string DatabaseCheckName = "database";
    internal const string ReadyTag = "ready";
    internal const string DatabaseTag = "database";
    internal const string LiveEndpointPath = "/health/live";
    internal const string ReadyEndpointPath = "/health/ready";
    internal const string HealthEndpointPath = "/api/health";

    internal static IServiceCollection AddApiHealthChecks(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<DatabaseHealthCheckCache>();
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>(
                name: DatabaseCheckName,
                failureStatus: HealthStatus.Unhealthy,
                tags: [ReadyTag, DatabaseTag],
                timeout: TimeSpan.FromSeconds(5));

        return services;
    }

    internal static IEndpointRouteBuilder MapApiHealthChecks(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        endpoints.MapHealthChecks(LiveEndpointPath, new HealthCheckOptions { Predicate = _ => false })
            .AllowAnonymous()
            .RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);

        endpoints.MapHealthChecks(ReadyEndpointPath, new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadyTag)
        })
            .AllowAnonymous()
            .RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);

        endpoints.MapHealthChecks(HealthEndpointPath, new HealthCheckOptions
        {
            Predicate = registration => registration.Tags.Contains(ReadyTag),
            ResultStatusCodes =
            {
                [HealthStatus.Healthy] = StatusCodes.Status200OK,
                [HealthStatus.Degraded] = StatusCodes.Status200OK,
                [HealthStatus.Unhealthy] = StatusCodes.Status503ServiceUnavailable
            },
            ResponseWriter = HealthCheckResponseWriter.WriteResponseAsync
        }).AllowAnonymous().RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);

        return endpoints;
    }
}
