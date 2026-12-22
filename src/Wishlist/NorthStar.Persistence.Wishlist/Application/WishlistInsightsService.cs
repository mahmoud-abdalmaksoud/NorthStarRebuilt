using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Wishlist.Contracts;

namespace NorthStar.Persistence.Wishlist.Application;

internal sealed class WishlistInsightsService(WishlistDbContext db) : IWishlistInsightsService
{
    public async Task<WishlistInsightsSnapshotDto> GetInsightsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        TimeZoneInfo storeTimeZone,
        int topLimit = 20,
        CancellationToken cancellationToken = default)
    {
        var fromDt = fromUtc.UtcDateTime;
        var toDt = toUtc.UtcDateTime;
        var prevFromDt = fromDt - (toDt - fromDt);
        var limit = Math.Clamp(topLimit, 1, 100);

        var currentSaveCounts = await db.Items.AsNoTracking()
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ProductId, x => x.Count, cancellationToken);

        var periodEvents = await db.ActivityEvents.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= fromDt && e.OccurredAtUtc < toDt)
            .Select(e => new { e.ProductId, e.EventType, e.OccurredAtUtc })
            .ToListAsync(cancellationToken);

        var prevAddsByProduct = await db.ActivityEvents.AsNoTracking()
            .Where(e => e.OccurredAtUtc >= prevFromDt && e.OccurredAtUtc < fromDt && e.EventType == "Added")
            .GroupBy(e => e.ProductId)
            .Select(g => new { ProductId = g.Key, Adds = g.Count() })
            .ToDictionaryAsync(x => x.ProductId, x => x.Adds, cancellationToken);

        var coverage = await db.CoverageMetadata.AsNoTracking()
            .OrderBy(c => c.ActivityTrackingStartedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var firstEventAt = coverage?.ActivityTrackingStartedAtUtc ?? await db.ActivityEvents.AsNoTracking()
            .OrderBy(e => e.OccurredAtUtc)
            .Select(e => (DateTime?)e.OccurredAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        DateTime? trackingStarted = firstEventAt.HasValue ? DateTime.SpecifyKind(firstEventAt.Value, DateTimeKind.Utc) : null;
        var hasFullCoverage = trackingStarted.HasValue && trackingStarted.Value <= fromDt;

        var periodByProduct = periodEvents
            .GroupBy(e => e.ProductId)
            .ToDictionary(
                g => g.Key,
                g => (Adds: g.Count(x => x.EventType == "Added"), Removes: g.Count(x => x.EventType == "Removed")));

        var allProductIds = currentSaveCounts.Keys
            .Concat(periodByProduct.Keys)
            .Distinct()
            .ToArray();

        var metrics = allProductIds.Select(pid =>
        {
            var saves = currentSaveCounts.GetValueOrDefault(pid, 0);
            var per = periodByProduct.GetValueOrDefault(pid);
            var prevAdds = prevAddsByProduct.GetValueOrDefault(pid, 0);
            return new WishlistProductMetricDto(
                pid,
                saves,
                per.Adds,
                per.Removes,
                per.Adds - per.Removes,
                prevAdds);
        }).ToArray();

        var mostWishlisted = metrics
            .Where(m => m.CurrentSaveCount > 0 || m.PeriodAdds > 0)
            .OrderByDescending(m => m.CurrentSaveCount)
            .ThenByDescending(m => m.PeriodAdds)
            .Take(limit)
            .ToArray();

        var rising = metrics
            .Where(m => m.PeriodAdds > m.PreviousPeriodAdds && m.PeriodAdds > 0)
            .OrderByDescending(m => m.PeriodAdds - m.PreviousPeriodAdds)
            .ThenByDescending(m => m.PeriodAdds)
            .Take(limit)
            .ToArray();

        var dailyMap = new Dictionary<DateOnly, (int Adds, int Removes)>();
        var startLocal = TimeZoneInfo.ConvertTimeFromUtc(fromDt, storeTimeZone).Date;
        var endLocal = TimeZoneInfo.ConvertTimeFromUtc(toDt.AddTicks(-1), storeTimeZone).Date;
        for (var d = startLocal; d <= endLocal; d = d.AddDays(1))
            dailyMap[DateOnly.FromDateTime(d)] = (0, 0);

        foreach (var ev in periodEvents)
        {
            var local = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(ev.OccurredAtUtc, DateTimeKind.Utc), storeTimeZone));
            var cur = dailyMap.GetValueOrDefault(local);
            dailyMap[local] = ev.EventType == "Added"
                ? (cur.Adds + 1, cur.Removes)
                : (cur.Adds, cur.Removes + 1);
        }

        var dailyTrend = dailyMap
            .OrderBy(kv => kv.Key)
            .Select(kv => new WishlistDailyActivityDto(kv.Key.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), kv.Value.Adds, kv.Value.Removes, kv.Value.Adds - kv.Value.Removes))
            .ToArray();

        return new WishlistInsightsSnapshotDto(
            fromUtc,
            toUtc,
            trackingStarted,
            hasFullCoverage,
            currentSaveCounts.Values.Sum(),
            currentSaveCounts.Count,
            periodEvents.Count(e => e.EventType == "Added"),
            periodEvents.Count(e => e.EventType == "Removed"),
            mostWishlisted,
            rising,
            dailyTrend);
    }
}
