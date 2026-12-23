using System.Reflection;
using NorthStar.Api.Common;
using NorthStarRebuilt.HealthChecks;
using NorthStarRebuilt.Logging;
using NorthStarRebuilt.Logging.Middleware;
using NorthStarRebuilt.Security;
using Serilog;

namespace NorthStarRebuilt.Startup;

internal static class MiddlewarePipelineExtensions
{
    internal static WebApplication UseNorthStarMiddleware(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var requestLogger = app.Services.GetRequiredService<Serilog.ILogger>();
        var httpsOptions = app.Configuration.GetSection($"{SecurityOptions.SectionName}:Https").Get<HttpsSecurityOptions>()
            ?? new HttpsSecurityOptions();

        app.UseForwardedHeaders();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging(options =>
        {
            options.Logger = requestLogger;
            SerilogSetup.ConfigureRequestLogging(options);
        });
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseExceptionHandler(new ExceptionHandlerOptions
        {
            SuppressDiagnosticsCallback = _ => true
        });
        app.UseStatusCodePages(async context =>
        {
            var http = context.HttpContext;
            await http.Response.WriteAsJsonAsync(
                ApiHttpErrors.Create(http, http.Response.StatusCode),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: http.RequestAborted);
        });

        if (!app.Environment.IsDevelopment())
        {
            if (httpsOptions.EnableHsts)
                app.UseHsts();
            if (httpsOptions.EnableHttpsRedirection)
                app.UseHttpsRedirection();
        }

        // Registered before UseRouting/auth/rate-limiting so Development Swagger UI static assets bypass API guards.
        if (app.Environment.IsDevelopment())
        {
            app.MapOpenApi().AllowAnonymous();
            app.UseSwaggerUI(options => options.SwaggerEndpoint("/openapi/v1.json", "NorthStar API v1"));
        }

        app.UseRouting();
        app.UseCors(AuthPolicies.SpaClient);
        app.UseAuthentication();
        app.UseMiddleware<UserContextLoggingMiddleware>();
        app.UseAuthorization();
        app.UseRateLimiter();
        app.UseRequestTimeouts();
        app.UseResponseCachingWithObservability();

        return app;
    }

    internal static WebApplication MapNorthStarEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Environment.IsDevelopment())
        {
            app.MapGet("/", () => Results.Redirect("/swagger/index.html")).AllowAnonymous();
        }
        else
        {
            app.MapGet("/", () => "Hello World!").AllowAnonymous();
        }

        var informationalVersion = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion ?? "unknown";
        var versionParts = informationalVersion.Split('+', 2);
        var version = versionParts[0];
        var commit = versionParts.Length > 1 && !string.IsNullOrWhiteSpace(versionParts[1])
            ? versionParts[1]
            : "unknown";

        app.MapGet("/version", (IWebHostEnvironment env) => Results.Ok(new
        {
            version,
            commit,
            environment = env.EnvironmentName,
            status = "ok"
        }))
            .AllowAnonymous()
            .RequireRateLimiting(AuthPolicies.HealthProbeRateLimit);

        app.MapApiHealthChecks();
        app.MapControllers();

        return app;
    }
}
