using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class StaffSessionValidator(
    AuthDbContext db,
    IOptions<StaffJwtOptions> staffOptions,
    TimeProvider timeProvider,
    IHostEnvironment? hostEnvironment = null) : IStaffSessionValidator
{
    private readonly StaffJwtOptions _options = staffOptions.Value;
    private bool IsMfaRequired => _options.RequireMfa || hostEnvironment?.IsDevelopment() != true;

    public async Task<StaffSessionValidationResult> ValidateAsync(
        string userId,
        Guid sessionId,
        int tokenPermissionVersion,
        bool isBackgroundPoll,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var session = await db.StaffSessions
            .Include(s => s.StaffProfile)
            .ThenInclude(p => p.Roles)
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is null)
            return Invalid("SessionNotFound");

        if (session.RevokedAtUtc is not null)
            return Invalid("SessionRevoked");

        if (session.AbsoluteExpiresAtUtc <= now)
            return Invalid("SessionAbsoluteExpired");

        if (session.LastActivityAtUtc.AddMinutes(_options.IdleTimeoutMinutes) <= now)
            return Invalid("SessionIdleExpired");

        var profile = session.StaffProfile;
        if (profile.Status != StaffAccountStatus.Active || (IsMfaRequired && !profile.MfaEnrolled))
            return Invalid("StaffAccountInactive");

        var isLockedOut = await db.Users.AsNoTracking()
            .AnyAsync(u => u.Id == userId && u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd > now, cancellationToken);
        if (isLockedOut)
            return Invalid("StaffAccountLockedOut");

        if (profile.PermissionVersion != tokenPermissionVersion || session.PermissionVersion != profile.PermissionVersion)
            return Invalid("PermissionVersionStale");

        if (!isBackgroundPoll && now - session.LastActivityAtUtc >= TimeSpan.FromSeconds(30))
        {
            await db.StaffSessions
                .Where(s => s.Id == session.Id && s.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.LastActivityAtUtc, now), cancellationToken);
        }

        var roles = profile.Roles.Select(r => r.RoleName).Order(StringComparer.Ordinal).ToArray();
        var permissions = StaffRolePermissions.ResolvePermissions(roles);

        return new StaffSessionValidationResult(
            IsValid: true,
            StaffId: profile.Id,
            UserId: userId,
            DisplayName: profile.DisplayName,
            SessionId: session.Id,
            PermissionVersion: profile.PermissionVersion,
            MfaVerifiedAtUtc: session.MfaVerifiedAtUtc,
            Roles: roles,
            Permissions: permissions);
    }

    private static StaffSessionValidationResult Invalid(string reason) =>
        new(false, Guid.Empty, string.Empty, string.Empty, Guid.Empty, 0, DateTimeOffset.MinValue, [], [], reason);
}

internal sealed class CustomerAccessValidator(AuthDbContext db) : ICustomerAccessValidator
{
    public async Task<bool> IsSuspendedAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
            return false;

        return await db.CustomerProfiles.AsNoTracking()
            .AnyAsync(c => c.UserId == userId && c.Status == CustomerAccountStatus.Suspended, cancellationToken);
    }
}
