using NorthStar.Application.Admin;
using NorthStar.Application.Admin.Reporting;
using Xunit;

namespace NorthStar.Admin.Tests;

public sealed class StoreDateRangeResolverTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 21, 15, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Not/A_Real_TimeZone_Id")]
    public void ResolveTimeZone_falls_back_to_utc_for_missing_or_invalid_ids(string? zoneId)
    {
        var tz = StoreDateRangeResolver.ResolveTimeZone(zoneId);
        Assert.Equal(TimeZoneInfo.Utc, tz);
    }

    [Fact]
    public void Resolve_handles_standard_presets_and_normalizes_currency()
    {
        var options = new StoreReportingOptions { Currency = "eur", TimeZoneId = "UTC" };
        var clock = new FixedTimeProvider(FixedNow);

        var today = StoreDateRangeResolver.Resolve(options, clock, "today", null, null);
        Assert.Equal("today", today.Preset);
        Assert.Equal("EUR", today.Currency);
        Assert.Equal(new DateOnly(2026, 11, 21), today.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 21), today.ToLocalDate);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero), today.FromUtc);
        Assert.Equal(new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.Zero), today.ToUtc);

        var seven = StoreDateRangeResolver.Resolve(options, clock, "7D", null, null);
        Assert.Equal("7d", seven.Preset);
        Assert.Equal(new DateOnly(2026, 11, 15), seven.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 21), seven.ToLocalDate);

        var ninety = StoreDateRangeResolver.Resolve(options, clock, "90d", null, null);
        Assert.Equal("90d", ninety.Preset);
        Assert.Equal(new DateOnly(2026, 8, 24), ninety.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 21), ninety.ToLocalDate);

        var fallback = StoreDateRangeResolver.Resolve(new StoreReportingOptions { Currency = " " }, clock, "unknown", null, null);
        Assert.Equal("30d", fallback.Preset);
        Assert.Equal("USD", fallback.Currency);
        Assert.Equal(new DateOnly(2026, 10, 23), fallback.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 21), fallback.ToLocalDate);
    }

    [Fact]
    public void Resolve_custom_swaps_reversed_dates_clamps_range_to_366_days_and_falls_back_when_incomplete()
    {
        var options = new StoreReportingOptions { Currency = "USD", TimeZoneId = "UTC" };
        var clock = new FixedTimeProvider(FixedNow);

        var reversed = StoreDateRangeResolver.Resolve(options, clock, "custom", new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 10));
        Assert.Equal("custom", reversed.Preset);
        Assert.Equal(new DateOnly(2026, 11, 10), reversed.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 20), reversed.ToLocalDate);

        var clamped = StoreDateRangeResolver.Resolve(options, clock, "custom", new DateOnly(2024, 1, 1), new DateOnly(2026, 11, 21));
        Assert.Equal("custom", clamped.Preset);
        Assert.Equal(new DateOnly(2026, 11, 21).AddDays(-366), clamped.FromLocalDate);
        Assert.Equal(new DateOnly(2026, 11, 21), clamped.ToLocalDate);

        var missingEnd = StoreDateRangeResolver.Resolve(options, clock, "custom", new DateOnly(2026, 11, 1), null);
        Assert.Equal("30d", missingEnd.Preset);
    }

    [Fact]
    public void LocalMidnightToUtc_handles_midnight_dst_spring_forward_gap_and_fall_back_overlap()
    {
        // Custom timezone where DST starts at 00:00 on Oct 4 (spring-forward gap 00:00..01:00)
        // and ends at 01:00 on Apr 5 (fall-back overlap 00:00..01:00 -> midnight is ambiguous).
        var transitionStart = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 10, 4);
        var transitionEnd = TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 4, 5);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), transitionStart, transitionEnd);
        var customTz = TimeZoneInfo.CreateCustomTimeZone(
            "MidnightDstTest", TimeSpan.FromHours(-3), "MidnightDstTest", "Standard", "Daylight", [rule]);

        // Spring-forward: 2026-10-04 00:00 is invalid -> advances to 01:00 local (-02:00) = 03:00Z
        var springUtc = StoreDateRangeResolver.LocalMidnightToUtc(new DateOnly(2026, 10, 4), customTz);
        Assert.Equal(new DateTimeOffset(2026, 10, 4, 3, 0, 0, TimeSpan.Zero), springUtc);

        // Fall-back: 2026-04-05 00:00 is ambiguous (-02:00 and -03:00) -> picks earliest (-02:00) = 02:00Z
        var fallUtc = StoreDateRangeResolver.LocalMidnightToUtc(new DateOnly(2026, 4, 5), customTz);
        Assert.Equal(new DateTimeOffset(2026, 4, 5, 2, 0, 0, TimeSpan.Zero), fallUtc);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
