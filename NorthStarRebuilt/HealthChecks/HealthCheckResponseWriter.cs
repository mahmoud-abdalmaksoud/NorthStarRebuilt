using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace NorthStarRebuilt.HealthChecks;

public static class HealthCheckResponseWriter
{
    private const string DurationFormat = @"hh\:mm\:ss\.fff";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task WriteResponseAsync(HttpContext httpContext, HealthReport report)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        ArgumentNullException.ThrowIfNull(report);

        httpContext.Response.ContentType = "application/json; charset=utf-8";

        var response = new HealthReportResponse(
            Status: report.Status.ToString(),
            Checks: report.Entries
                .Select(entry => new HealthCheckEntryResponse(
                    Name: entry.Key,
                    Status: entry.Value.Status.ToString(),
                    Description: entry.Value.Description ?? GetDefaultDescription(entry.Value.Status),
                    Duration: FormatDuration(entry.Value.Duration)))
                .ToArray(),
            TotalDuration: FormatDuration(report.TotalDuration));

        await JsonSerializer.SerializeAsync(
            httpContext.Response.Body,
            response,
            SerializerOptions,
            httpContext.RequestAborted);
    }

    private static string FormatDuration(TimeSpan duration) =>
        duration.ToString(DurationFormat, CultureInfo.InvariantCulture);

    private static string GetDefaultDescription(HealthStatus status) => status switch
    {
        HealthStatus.Healthy => "Health check succeeded.",
        HealthStatus.Degraded => "Health check reported degraded status.",
        _ => "Health check failed."
    };

    private sealed record HealthReportResponse(
        string Status,
        IReadOnlyList<HealthCheckEntryResponse> Checks,
        string TotalDuration);

    private sealed record HealthCheckEntryResponse(
        string Name,
        string Status,
        string Description,
        string Duration);
}
