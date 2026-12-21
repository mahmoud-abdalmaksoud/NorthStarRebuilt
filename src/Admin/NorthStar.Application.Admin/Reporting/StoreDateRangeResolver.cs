namespace NorthStar.Application.Admin.Reporting;

public sealed record ResolvedReportingWindow(
    string Preset,
    string TimeZoneId,
    TimeZoneInfo TimeZone,
    string Currency,
    DateOnly FromLocalDate,
    DateOnly ToLocalDate,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc);

public static class StoreDateRangeResolver
{
    public static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId.Trim());
        }
        catch
        {
            return TimeZoneInfo.Utc;
        }
    }

    public static ResolvedReportingWindow Resolve(
        StoreReportingOptions options,
        TimeProvider timeProvider,
        string? preset,
        DateOnly? fromDate,
        DateOnly? toDate)
    {
        var tz = ResolveTimeZone(options.TimeZoneId);
        var nowUtc = timeProvider.GetUtcNow();
        var nowLocal = TimeZoneInfo.ConvertTime(nowUtc, tz);
        var today = DateOnly.FromDateTime(nowLocal.DateTime);

        var normalizedPreset = (preset ?? "30d").Trim().ToLowerInvariant();
        DateOnly start;
        DateOnly end;

        switch (normalizedPreset)
        {
            case "today":
                start = today;
                end = today;
                break;
            case "7d":
                start = today.AddDays(-6);
                end = today;
                break;
            case "90d":
                start = today.AddDays(-89);
                end = today;
                break;
            case "custom" when fromDate.HasValue && toDate.HasValue:
                start = fromDate.Value <= toDate.Value ? fromDate.Value : toDate.Value;
                end = toDate.Value >= fromDate.Value ? toDate.Value : fromDate.Value;
                if (end.DayNumber - start.DayNumber > 366)
                    start = end.AddDays(-366);
                break;
            default:
                normalizedPreset = "30d";
                start = today.AddDays(-29);
                end = today;
                break;
        }

        var fromUtc = LocalMidnightToUtc(start, tz);
        var toUtc = LocalMidnightToUtc(end.AddDays(1), tz);

        return new ResolvedReportingWindow(
            normalizedPreset,
            tz.Id,
            tz,
            string.IsNullOrWhiteSpace(options.Currency) ? "USD" : options.Currency.ToUpperInvariant(),
            start,
            end,
            fromUtc,
            toUtc);
    }

    /// <summary>
    /// Converts a local calendar date midnight to UTC safely across DST spring-forward gaps and fall-back overlaps.
    /// </summary>
    public static DateTimeOffset LocalMidnightToUtc(DateOnly date, TimeZoneInfo tz)
    {
        var local = date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local))
        {
            // Spring-forward gap at midnight (e.g. some Southern Hemisphere zones): advance to first valid instant.
            while (tz.IsInvalidTime(local))
                local = local.AddMinutes(30);
        }

        if (tz.IsAmbiguousTime(local))
        {
            // Fall-back overlap: pick the earliest (larger UTC offset) occurrence for consistent half-open interval start.
            var offsets = tz.GetAmbiguousTimeOffsets(local);
            var earliestOffset = offsets.Max();
            return new DateTimeOffset(local, earliestOffset).ToUniversalTime();
        }

        var offset = tz.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}
