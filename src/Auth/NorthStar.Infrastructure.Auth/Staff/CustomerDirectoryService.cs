using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class CustomerDirectoryService(
    AuthDbContext db,
    UserManager<IdentityUser> users,
    IRefreshTokenService refreshTokens,
    TimeProvider timeProvider,
    IAuditWriter auditWriter) : ICustomerDirectoryService
{
    public async Task<CustomerDirectoryPage> SearchAsync(CustomerDirectoryFilter filter, CancellationToken cancellationToken = default)
    {
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);

        var query = BuildCustomerQuery();

        if (!string.IsNullOrWhiteSpace(filter.Search))
        {
            var term = filter.Search.Trim();
            query = query.Where(c =>
                c.Email.Contains(term) ||
                (c.FullName != null && c.FullName.Contains(term)) ||
                c.UserId == term);
        }

        if (!string.IsNullOrWhiteSpace(filter.Status) && Enum.TryParse<CustomerAccountStatus>(filter.Status, true, out var parsedStatus))
        {
            query = query.Where(c => c.Status == parsedStatus);
        }

        if (filter.RegisteredFromUtc.HasValue)
            query = query.Where(c => c.RegisteredAtUtc != null && c.RegisteredAtUtc >= filter.RegisteredFromUtc.Value);

        if (filter.RegisteredToUtc.HasValue)
            query = query.Where(c => c.RegisteredAtUtc != null && c.RegisteredAtUtc < filter.RegisteredToUtc.Value);

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderByDescending(c => c.RegisteredAtUtc.HasValue)
            .ThenByDescending(c => c.RegisteredAtUtc)
            .ThenBy(c => c.Email)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(c => new CustomerDirectoryRecord(
                c.UserId,
                c.Email,
                c.FullName,
                c.RegisteredAtUtc,
                c.RegisteredAtUtc == null,
                c.Status.ToString(),
                c.SuspendedAtUtc,
                c.SuspensionReason))
            .ToListAsync(cancellationToken);

        return new CustomerDirectoryPage(items, page, pageSize, total);
    }

    public async Task<CustomerDetailRecord?> GetByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return null;

        var isStaff = await db.StaffProfiles.AsNoTracking().AnyAsync(s => s.UserId == userId, cancellationToken);
        if (isStaff)
            return null;

        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (user is null)
            return null;

        var profile = await db.CustomerProfiles.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        var history = await db.CustomerStatusHistory.AsNoTracking()
            .Where(h => h.UserId == userId)
            .OrderByDescending(h => h.OccurredAtUtc)
            .Take(50)
            .Select(h => new CustomerStatusHistoryRecord(
                h.Id,
                h.PreviousStatus.ToString(),
                h.NewStatus.ToString(),
                h.Reason,
                h.ActorId,
                h.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        var status = profile?.Status ?? CustomerAccountStatus.Active;
        var version = profile?.RowVersion is { Length: > 0 } rv ? Convert.ToBase64String(rv) : string.Empty;

        return new CustomerDetailRecord(
            user.Id,
            user.Email ?? string.Empty,
            profile?.FullName,
            profile?.RegisteredAtUtc,
            profile?.RegisteredAtUtc is null,
            status.ToString(),
            profile?.SuspendedAtUtc,
            profile?.SuspendedBy,
            profile?.SuspensionReason,
            version,
            history);
    }

    public async Task<IReadOnlyList<string>> FindMatchingCustomerIdsAsync(
        string searchTerm,
        int maxResults = 200,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(searchTerm))
            return [];

        var term = searchTerm.Trim();
        var cap = Math.Clamp(maxResults, 1, 500);
        return await BuildCustomerQuery()
            .Where(c => c.Email.Contains(term) || (c.FullName != null && c.FullName.Contains(term)))
            .Select(c => c.UserId)
            .Take(cap)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, CustomerDirectoryRecord>> GetByIdsAsync(
        IReadOnlyCollection<string> userIds,
        CancellationToken cancellationToken = default)
    {
        if (userIds.Count == 0)
            return new Dictionary<string, CustomerDirectoryRecord>(StringComparer.Ordinal);

        var distinctIds = userIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).Take(500).ToArray();
        var records = await BuildCustomerQuery()
            .Where(c => distinctIds.Contains(c.UserId))
            .Select(c => new CustomerDirectoryRecord(
                c.UserId,
                c.Email,
                c.FullName,
                c.RegisteredAtUtc,
                c.RegisteredAtUtc == null,
                c.Status.ToString(),
                c.SuspendedAtUtc,
                c.SuspensionReason))
            .ToListAsync(cancellationToken);

        return records.ToDictionary(r => r.UserId, StringComparer.Ordinal);
    }

    public async Task<CustomerMetricsSnapshot> GetMetricsAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        int recentLimit = 5,
        CancellationToken cancellationToken = default)
    {
        var query = BuildCustomerQuery();
        var total = await query.CountAsync(cancellationToken);
        var suspended = await query.CountAsync(c => c.Status == CustomerAccountStatus.Suspended, cancellationToken);
        var active = total - suspended;
        var registeredInPeriod = await query.CountAsync(
            c => c.RegisteredAtUtc != null && c.RegisteredAtUtc >= fromUtc && c.RegisteredAtUtc < toUtc,
            cancellationToken);
        var unknownRegistrationCount = await query.CountAsync(c => c.RegisteredAtUtc == null, cancellationToken);

        var recent = await query
            .Where(c => c.RegisteredAtUtc != null)
            .OrderByDescending(c => c.RegisteredAtUtc)
            .Take(Math.Clamp(recentLimit, 1, 20))
            .Select(c => new CustomerDirectoryRecord(
                c.UserId,
                c.Email,
                c.FullName,
                c.RegisteredAtUtc,
                false,
                c.Status.ToString(),
                c.SuspendedAtUtc,
                c.SuspensionReason))
            .ToListAsync(cancellationToken);

        return new CustomerMetricsSnapshot(total, active, suspended, registeredInPeriod, unknownRegistrationCount, recent);
    }

    public Task<Result<CustomerDetailRecord>> SuspendAsync(
        string userId,
        string reason,
        string? expectedVersion,
        StaffActorContext actor,
        CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(userId, CustomerAccountStatus.Suspended, reason, expectedVersion, actor, cancellationToken);

    public Task<Result<CustomerDetailRecord>> ReactivateAsync(
        string userId,
        string reason,
        string? expectedVersion,
        StaffActorContext actor,
        CancellationToken cancellationToken = default) =>
        ChangeStatusAsync(userId, CustomerAccountStatus.Active, reason, expectedVersion, actor, cancellationToken);

    private async Task<Result<CustomerDetailRecord>> ChangeStatusAsync(
        string userId,
        CustomerAccountStatus targetStatus,
        string reason,
        string? expectedVersion,
        StaffActorContext actor,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<CustomerDetailRecord>.Failure(StaffErrors.ReasonRequired);

        var isStaff = await db.StaffProfiles.AsNoTracking().AnyAsync(s => s.UserId == userId, cancellationToken);
        if (isStaff)
            return Result<CustomerDetailRecord>.Failure(StaffErrors.CustomerNotFound);

        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return Result<CustomerDetailRecord>.Failure(StaffErrors.CustomerNotFound);

        var now = timeProvider.GetUtcNow();
        var profile = await db.CustomerProfiles.SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);

        if (profile is not null && !string.IsNullOrWhiteSpace(expectedVersion))
        {
            var currentVersion = Convert.ToBase64String(profile.RowVersion);
            if (!string.Equals(currentVersion, expectedVersion.Trim(), StringComparison.Ordinal))
                return Result<CustomerDetailRecord>.Failure(StaffErrors.Concurrency);
        }

        var previousStatus = profile?.Status ?? CustomerAccountStatus.Active;
        if (profile is null)
        {
            profile = new CustomerProfile
            {
                UserId = userId,
                RegisteredAtUtc = null,
                Status = targetStatus,
                UpdatedAtUtc = now
            };
            db.CustomerProfiles.Add(profile);
        }

        profile.Status = targetStatus;
        profile.UpdatedAtUtc = now;
        if (targetStatus == CustomerAccountStatus.Suspended)
        {
            profile.SuspendedAtUtc = now;
            profile.SuspendedBy = actor.ActorId;
            profile.SuspensionReason = reason.Trim();
        }
        else
        {
            profile.SuspendedAtUtc = null;
            profile.SuspendedBy = null;
            profile.SuspensionReason = null;
        }

        db.CustomerStatusHistory.Add(new CustomerStatusHistory
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            PreviousStatus = previousStatus,
            NewStatus = targetStatus,
            Reason = reason.Trim(),
            ActorId = actor.ActorId,
            OccurredAtUtc = now
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<CustomerDetailRecord>.Failure(StaffErrors.Concurrency);
        }

        if (targetStatus == CustomerAccountStatus.Suspended)
        {
            await refreshTokens.RevokeAllForUserAsync(userId, cancellationToken);
            await users.UpdateSecurityStampAsync(user);
        }

        await auditWriter.WriteAsync(new AuditEntry(
            Action: targetStatus == CustomerAccountStatus.Suspended ? "customer.suspended" : "customer.reactivated",
            EntityType: "Customer",
            EntityId: userId,
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason,
            BeforeValues: new Dictionary<string, object?> { ["status"] = previousStatus.ToString() },
            AfterValues: new Dictionary<string, object?> { ["status"] = targetStatus.ToString() }),
            cancellationToken);

        var updated = await GetByIdAsync(userId, cancellationToken);
        return updated is null
            ? Result<CustomerDetailRecord>.Failure(StaffErrors.CustomerNotFound)
            : Result<CustomerDetailRecord>.Success(updated);
    }

    private IQueryable<CustomerProjection> BuildCustomerQuery() =>
        from u in db.Users.AsNoTracking()
        where !db.StaffProfiles.Any(s => s.UserId == u.Id)
        join p in db.CustomerProfiles.AsNoTracking() on u.Id equals p.UserId into profiles
        from profile in profiles.DefaultIfEmpty()
        select new CustomerProjection
        {
            UserId = u.Id,
            Email = u.Email ?? string.Empty,
            FullName = profile != null ? profile.FullName : null,
            RegisteredAtUtc = profile != null ? profile.RegisteredAtUtc : null,
            Status = profile != null ? profile.Status : CustomerAccountStatus.Active,
            SuspendedAtUtc = profile != null ? profile.SuspendedAtUtc : null,
            SuspensionReason = profile != null ? profile.SuspensionReason : null
        };

    private sealed class CustomerProjection
    {
        public string UserId { get; init; } = string.Empty;
        public string Email { get; init; } = string.Empty;
        public string? FullName { get; init; }
        public DateTimeOffset? RegisteredAtUtc { get; init; }
        public CustomerAccountStatus Status { get; init; }
        public DateTimeOffset? SuspendedAtUtc { get; init; }
        public string? SuspensionReason { get; init; }
    }
}
