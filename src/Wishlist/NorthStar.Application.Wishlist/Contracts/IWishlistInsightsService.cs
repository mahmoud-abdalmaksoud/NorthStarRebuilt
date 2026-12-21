namespace NorthStar.Application.Wishlist.Contracts;

public sealed record WishlistProductMetricDto(
    Guid ProductId,
    int CurrentSaveCount,
    int PeriodAdds,
    int PeriodRemoves,
    int NetPeriodDelta,
    int PreviousPeriodAdds);

public sealed record WishlistDailyActivityDto(
    string LocalDate,
    int Adds,
    int Removes,
    int NetDelta);

public sealed record WishlistInsightsSnapshotDto(
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    DateTime? ActivityTrackingStartedAtUtc,
    bool HasFullPeriodCoverage,
    int TotalActiveSaves,
    int DistinctWishlistedProducts,
    int PeriodTotalAdds,
    int PeriodTotalRemoves,
    IReadOnlyList<WishlistProductMetricDto> MostWishlisted,
    IReadOnlyList<WishlistProductMetricDto> RisingProducts,
    IReadOnlyList<WishlistDailyActivityDto> DailyTrend);

public interface IWishlistInsightsService
{
    Task<WishlistInsightsSnapshotDto> GetInsightsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        TimeZoneInfo storeTimeZone,
        int topLimit = 20,
        CancellationToken cancellationToken = default);
}
