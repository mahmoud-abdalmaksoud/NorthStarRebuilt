using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Admin.Audit;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;

namespace NorthStar.Infrastructure.Admin.Auditing;

public sealed class AuditOptions
{
    public const string SectionName = "Audit";
    public int RetentionDays { get; init; } = 365;
    public int CleanupIntervalMinutes { get; init; } = 60;
    public bool EnableRetentionWorker { get; init; } = true;
}

internal sealed class SqlAuditWriter(
    AuditDbContext db,
    ICorrelationContext correlation,
    TimeProvider timeProvider) : IAuditWriter
{
    public async Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        var record = new AuditEventRecord
        {
            Id = Guid.CreateVersion7(),
            OccurredAtUtc = entry.OccurredAtUtc ?? timeProvider.GetUtcNow(),
            ActorId = Truncate(entry.ActorId, 128),
            ActorDisplayName = AuditPayloadSanitizer.SanitizeText(entry.ActorDisplayName, 160),
            StaffSessionId = TruncateNullable(entry.StaffSessionId, 64),
            Action = Truncate(entry.Action, 120),
            EntityType = Truncate(entry.EntityType, 80),
            EntityId = Truncate(entry.EntityId, 128),
            Result = Truncate(entry.Result, 32),
            Reason = AuditPayloadSanitizer.SanitizeText(entry.Reason, 500),
            BeforeJson = AuditPayloadSanitizer.SanitizeToJson(entry.BeforeValues),
            AfterJson = AuditPayloadSanitizer.SanitizeToJson(entry.AfterValues),
            OperationId = TruncateNullable(entry.OperationId, 128),
            CorrelationId = TruncateNullable(correlation.CorrelationId, 128),
            TraceId = TruncateNullable(correlation.TraceId, 128)
        };

        db.AuditEvents.Add(record);
        await db.SaveChangesAsync(cancellationToken);
    }

    private static string Truncate(string value, int maxLength)
    {
        var trimmed = string.IsNullOrWhiteSpace(value) ? "unknown" : value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static string? TruncateNullable(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }
}

internal sealed class AuditReadRepository(AuditDbContext db) : IAuditReadRepository
{
    public async Task<AuditPagedResult> SearchAsync(AuditSearchFilter filter, CancellationToken cancellationToken = default)
    {
        var query = ApplyFilter(db.AuditEvents.AsNoTracking(), filter);
        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(e => ToDto(e))
            .ToListAsync(cancellationToken);

        return new AuditPagedResult(items, filter.Page, filter.PageSize, total);
    }

    public async Task<AuditEventDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
        await db.AuditEvents.AsNoTracking()
            .Where(e => e.Id == id)
            .Select(e => ToDto(e))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<AuditEventDto>> ExportBatchAsync(AuditSearchFilter filter, int maxRows, CancellationToken cancellationToken = default) =>
        await ApplyFilter(db.AuditEvents.AsNoTracking(), filter)
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Take(maxRows)
            .Select(e => ToDto(e))
            .ToListAsync(cancellationToken);

    private static IQueryable<AuditEventRecord> ApplyFilter(IQueryable<AuditEventRecord> query, AuditSearchFilter filter)
    {
        if (filter.FromUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc >= filter.FromUtc.Value);
        if (filter.ToUtc.HasValue)
            query = query.Where(e => e.OccurredAtUtc < filter.ToUtc.Value);
        if (!string.IsNullOrWhiteSpace(filter.ActorId))
        {
            var actor = filter.ActorId.Trim();
            query = query.Where(e => e.ActorId == actor || (e.ActorDisplayName != null && e.ActorDisplayName.Contains(actor)));
        }
        if (!string.IsNullOrWhiteSpace(filter.Action))
        {
            var action = filter.Action.Trim();
            query = query.Where(e => e.Action.Contains(action));
        }
        if (!string.IsNullOrWhiteSpace(filter.EntityType))
        {
            var entityType = filter.EntityType.Trim();
            query = query.Where(e => e.EntityType == entityType);
        }
        if (!string.IsNullOrWhiteSpace(filter.EntityId))
        {
            var entityId = filter.EntityId.Trim();
            query = query.Where(e => e.EntityId == entityId);
        }
        if (!string.IsNullOrWhiteSpace(filter.Result))
        {
            var result = filter.Result.Trim();
            query = query.Where(e => e.Result == result);
        }
        if (!string.IsNullOrWhiteSpace(filter.TraceId))
        {
            var traceId = filter.TraceId.Trim();
            query = query.Where(e => e.TraceId == traceId || e.CorrelationId == traceId);
        }
        if (!string.IsNullOrWhiteSpace(filter.OperationId))
        {
            var opId = filter.OperationId.Trim();
            query = query.Where(e => e.OperationId == opId);
        }

        return query;
    }

    private static AuditEventDto ToDto(AuditEventRecord e) => new(
        e.Id, e.OccurredAtUtc, e.ActorId, e.ActorDisplayName, e.StaffSessionId,
        e.Action, e.EntityType, e.EntityId, e.Result, e.Reason,
        e.BeforeJson, e.AfterJson, e.OperationId, e.CorrelationId, e.TraceId);
}

public sealed class AuditRetentionCleaner(
    IServiceScopeFactory scopeFactory,
    IOptions<AuditOptions> options,
    TimeProvider timeProvider,
    ILogger<AuditRetentionCleaner> logger)
{
    public async Task<int> PurgeExpiredAsync(CancellationToken cancellationToken = default)
    {
        var retentionDays = Math.Clamp(options.Value.RetentionDays, 30, 3650);
        var cutoff = timeProvider.GetUtcNow().AddDays(-retentionDays);
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        var deleted = await db.AuditEvents
            .Where(e => e.OccurredAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        if (deleted > 0)
        {
            logger.LogInformation("Audit retention purged {DeletedCount} events older than {CutoffUtc:O}.", deleted, cutoff);
        }

        return deleted;
    }
}

internal sealed class AuditRetentionBackgroundService(
    AuditRetentionCleaner cleaner,
    IOptions<AuditOptions> options,
    ILogger<AuditRetentionBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.EnableRetentionWorker)
            return;

        var interval = TimeSpan.FromMinutes(Math.Clamp(options.Value.CleanupIntervalMinutes, 5, 1440));
        using var timer = new PeriodicTimer(interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await cleaner.PurgeExpiredAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Audit retention cleanup cycle failed.");
            }
        }
    }
}
