using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class StaffManagementService(
    AuthDbContext db,
    UserManager<IdentityUser> users,
    IStaffInvitationEmailSender emailSender,
    IOptions<StaffJwtOptions> options,
    TimeProvider timeProvider,
    IAuditWriter auditWriter) : IStaffManagementService
{
    private readonly StaffJwtOptions _options = options.Value;

    public async Task<Result<StaffPagedResult>> ListAsync(
        string? search,
        string? role,
        string? status,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var query = from p in db.StaffProfiles.AsNoTracking()
                    join u in db.Users.AsNoTracking() on p.UserId equals u.Id
                    select new { Profile = p, Email = u.Email ?? string.Empty };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x => x.Profile.DisplayName.Contains(term) || x.Email.Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(role) && StaffRoles.IsValid(role))
        {
            var r = role.Trim();
            query = query.Where(x => x.Profile.Roles.Any(a => a.RoleName == r));
        }

        if (!string.IsNullOrWhiteSpace(status) && Enum.TryParse<StaffAccountStatus>(status, true, out var parsedStatus))
        {
            query = query.Where(x => x.Profile.Status == parsedStatus);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(x => x.Profile.DisplayName)
            .ThenBy(x => x.Profile.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Profile.Id,
                x.Profile.UserId,
                x.Email,
                x.Profile.DisplayName,
                x.Profile.Status,
                x.Profile.MfaEnrolled,
                x.Profile.CreatedAtUtc,
                Roles = x.Profile.Roles.Select(r => r.RoleName).ToList(),
                ActiveSessionCount = x.Profile.Sessions.Count(s => s.RevokedAtUtc == null && s.AbsoluteExpiresAtUtc > now),
                LastActivityAtUtc = x.Profile.Sessions.Max(s => (DateTimeOffset?)s.LastActivityAtUtc)
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(x =>
        {
            var sortedRoles = x.Roles.Order(StringComparer.Ordinal).ToArray();
            return new StaffSummaryDto(
                x.Id, x.UserId, x.Email, x.DisplayName, x.Status.ToString(), x.MfaEnrolled,
                sortedRoles, StaffRolePermissions.ResolvePermissions(sortedRoles),
                x.ActiveSessionCount, x.CreatedAtUtc, x.LastActivityAtUtc);
        }).ToArray();

        var invites = await db.StaffInvitations.AsNoTracking()
            .Where(i => i.AcceptedAtUtc == null && i.RevokedAtUtc == null && i.ExpiresAtUtc > now)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(50)
            .ToListAsync(cancellationToken);

        var inviteDtos = invites.Select(i => ToInvitationDto(i, now)).ToArray();
        return Result<StaffPagedResult>.Success(new StaffPagedResult(items, inviteDtos, page, pageSize, total));
    }

    public async Task<Result<StaffDetailDto>> GetByIdAsync(Guid staffId, CancellationToken cancellationToken = default)
    {
        var profile = await db.StaffProfiles
            .AsNoTracking()
            .Include(p => p.Roles)
            .Include(p => p.Sessions)
            .SingleOrDefaultAsync(p => p.Id == staffId, cancellationToken);

        if (profile is null)
            return Result<StaffDetailDto>.Failure(StaffErrors.StaffNotFound);

        var user = await users.FindByIdAsync(profile.UserId);
        return Result<StaffDetailDto>.Success(ToDetailDto(profile, user?.Email ?? string.Empty));
    }

    public IReadOnlyList<StaffRoleDefinitionDto> GetRoleDefinitions() =>
        StaffRoles.All.Select(r => new StaffRoleDefinitionDto(r, StaffRolePermissions.GetPermissionsForRole(r))).ToArray();

    public async Task<Result<StaffInvitationDto>> CreateInvitationAsync(
        string email,
        string displayName,
        IReadOnlyList<string> roles,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@') || email.Trim().Length > 256)
            return Result<StaffInvitationDto>.Failure(NorthStar.Application.Auth.AuthErrors.InvalidEmail);
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 120)
            return Result<StaffInvitationDto>.Failure(new Error("auth.invalid_display_name", "Enter a display name (1-120 characters).", ErrorKind.Validation, "DisplayName"));

        var validatedRoles = ValidateRoles(roles);
        if (!validatedRoles.IsSuccess)
            return Result<StaffInvitationDto>.Failure(validatedRoles.Errors);

        var trimmedEmail = email.Trim();
        var normalizedEmail = users.NormalizeEmail(trimmedEmail) ?? trimmedEmail.ToUpperInvariant();
        var now = timeProvider.GetUtcNow();

        var existingUser = await users.FindByEmailAsync(trimmedEmail);
        if (existingUser is not null)
            return Result<StaffInvitationDto>.Failure(StaffErrors.InvitationAlreadyExists);

        var pendingExists = await db.StaffInvitations.AnyAsync(
            i => i.NormalizedEmail == normalizedEmail && i.AcceptedAtUtc == null && i.RevokedAtUtc == null && i.ExpiresAtUtc > now,
            cancellationToken);
        if (pendingExists)
            return Result<StaffInvitationDto>.Failure(StaffErrors.InvitationAlreadyExists);

        var plainToken = RefreshTokenSecret.Generate();
        var tokenHash = RefreshTokenSecret.Hash(plainToken);
        var invitation = new StaffInvitation
        {
            Id = Guid.CreateVersion7(),
            Email = trimmedEmail,
            NormalizedEmail = normalizedEmail,
            DisplayName = displayName.Trim(),
            RolesJson = JsonSerializer.Serialize(validatedRoles.Value),
            TokenHash = tokenHash,
            InvitedByUserId = actor.ActorId,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddHours(Math.Clamp(_options.InvitationExpirationHours, 1, 168))
        };

        db.StaffInvitations.Add(invitation);
        await db.SaveChangesAsync(cancellationToken);

        if (emailSender.IsConfigured)
        {
            await emailSender.SendInvitationAsync(invitation.Email, invitation.DisplayName, plainToken, invitation.ExpiresAtUtc, cancellationToken);
        }

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.invitation_created",
            EntityType: "StaffInvitation",
            EntityId: invitation.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["email"] = invitation.Email,
                ["displayName"] = invitation.DisplayName,
                ["roles"] = validatedRoles.Value,
                ["emailDelivered"] = emailSender.IsConfigured
            }), cancellationToken);

        return Result<StaffInvitationDto>.Success(ToInvitationDto(invitation, now, emailSender.IsConfigured ? null : plainToken));
    }

    public async Task<Result<StaffInvitationDto>> ResendInvitationAsync(
        Guid invitationId,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var invitation = await db.StaffInvitations.SingleOrDefaultAsync(i => i.Id == invitationId, cancellationToken);
        if (invitation is null || invitation.AcceptedAtUtc.HasValue || invitation.RevokedAtUtc.HasValue)
            return Result<StaffInvitationDto>.Failure(StaffErrors.InvitationNotFound);

        var plainToken = RefreshTokenSecret.Generate();
        var tokenHash = RefreshTokenSecret.Hash(plainToken);
        invitation.TokenHash = tokenHash;
        invitation.ExpiresAtUtc = now.AddHours(Math.Clamp(_options.InvitationExpirationHours, 1, 168));
        await db.SaveChangesAsync(cancellationToken);

        if (emailSender.IsConfigured)
        {
            await emailSender.SendInvitationAsync(invitation.Email, invitation.DisplayName, plainToken, invitation.ExpiresAtUtc, cancellationToken);
        }

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.invitation_resent",
            EntityType: "StaffInvitation",
            EntityId: invitation.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId), cancellationToken);

        return Result<StaffInvitationDto>.Success(ToInvitationDto(invitation, now, emailSender.IsConfigured ? null : plainToken));
    }

    public async Task<Result<Unit>> RevokeInvitationAsync(
        Guid invitationId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<Unit>.Failure(StaffErrors.ReasonRequired);

        var now = timeProvider.GetUtcNow();
        var invitation = await db.StaffInvitations.SingleOrDefaultAsync(i => i.Id == invitationId, cancellationToken);
        if (invitation is null || invitation.AcceptedAtUtc.HasValue)
            return Result<Unit>.Failure(StaffErrors.InvitationNotFound);

        if (!invitation.RevokedAtUtc.HasValue)
        {
            invitation.RevokedAtUtc = now;
            await db.SaveChangesAsync(cancellationToken);

            await auditWriter.WriteAsync(new AuditEntry(
                Action: "staff.invitation_revoked",
                EntityType: "StaffInvitation",
                EntityId: invitation.Id.ToString("D"),
                Result: "Succeeded",
                ActorId: actor.ActorId,
                ActorDisplayName: actor.ActorDisplayName,
                StaffSessionId: actor.StaffSessionId,
                Reason: reason), cancellationToken);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<StaffDetailDto>> UpdateRolesAsync(
        Guid staffId,
        IReadOnlyList<string> roles,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<StaffDetailDto>.Failure(StaffErrors.ReasonRequired);

        var validatedRoles = ValidateRoles(roles);
        if (!validatedRoles.IsSuccess)
            return Result<StaffDetailDto>.Failure(validatedRoles.Errors);

        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Lock active SuperAdmin staff rows to prevent concurrent last-owner removal!
        var activeSuperAdminIds = await db.StaffProfiles
            .FromSqlRaw("SELECT p.* FROM [auth].[StaffProfiles] AS p WITH (UPDLOCK, HOLDLOCK) INNER JOIN [auth].[StaffRoleAssignments] AS r ON p.[Id] = r.[StaffProfileId] WHERE p.[Status] = 1 AND r.[RoleName] = 'SuperAdmin'")
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);

        var profile = await db.StaffProfiles
            .Include(p => p.Roles)
            .Include(p => p.Sessions)
            .SingleOrDefaultAsync(p => p.Id == staffId, cancellationToken);

        if (profile is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffDetailDto>.Failure(StaffErrors.StaffNotFound);
        }

        var oldRoles = profile.Roles.Select(r => r.RoleName).Order(StringComparer.Ordinal).ToArray();
        var newRoles = validatedRoles.Value;

        var wasActiveSuperAdmin = activeSuperAdminIds.Contains(profile.Id);
        var willStillBeSuperAdmin = newRoles.Contains(StaffRoles.SuperAdmin, StringComparer.Ordinal);
        if (wasActiveSuperAdmin && !willStillBeSuperAdmin && activeSuperAdminIds.Distinct().Count() <= 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffDetailDto>.Failure(StaffErrors.LastSuperAdminProtected);
        }

        db.StaffRoleAssignments.RemoveRange(profile.Roles);
        profile.Roles.Clear();
        foreach (var roleName in newRoles)
        {
            profile.Roles.Add(new StaffRoleAssignment
            {
                StaffProfileId = profile.Id,
                RoleName = roleName,
                AssignedAtUtc = now,
                AssignedBy = actor.ActorId
            });
        }

        profile.PermissionVersion++;
        profile.UpdatedAtUtc = now;

        // Revoke active sessions on permission change so new/reduced privileges take effect cleanly on re-auth or live check
        foreach (var session in profile.Sessions.Where(s => s.RevokedAtUtc == null))
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = "RolesChanged";
        }

        var roleChangeChallenges = await db.StaffMfaChallenges
            .Where(c => c.StaffProfileId == profile.Id && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);
        foreach (var challenge in roleChangeChallenges)
            challenge.ConsumedAtUtc = now;

        // Revoke pending invitations issued by this staff member if they no longer hold StaffManage.
        if (!StaffRolePermissions.ResolvePermissions(newRoles).Contains(AdminPermissions.StaffManage, StringComparer.Ordinal))
        {
            var pendingInvitations = await db.StaffInvitations
                .Where(i => i.InvitedByUserId == profile.UserId && i.AcceptedAtUtc == null && i.RevokedAtUtc == null)
                .ToListAsync(cancellationToken);
            foreach (var invitation in pendingInvitations)
            {
                invitation.RevokedAtUtc = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.roles_updated",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason,
            BeforeValues: new Dictionary<string, object?> { ["roles"] = oldRoles },
            AfterValues: new Dictionary<string, object?> { ["roles"] = newRoles, ["permissionVersion"] = profile.PermissionVersion }),
            cancellationToken);

        var user = await users.FindByIdAsync(profile.UserId);
        return Result<StaffDetailDto>.Success(ToDetailDto(profile, user?.Email ?? string.Empty));
    }

    public async Task<Result<StaffDetailDto>> SuspendAsync(
        Guid staffId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<StaffDetailDto>.Failure(StaffErrors.ReasonRequired);

        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        var activeSuperAdminIds = await db.StaffProfiles
            .FromSqlRaw("SELECT p.* FROM [auth].[StaffProfiles] AS p WITH (UPDLOCK, HOLDLOCK) INNER JOIN [auth].[StaffRoleAssignments] AS r ON p.[Id] = r.[StaffProfileId] WHERE p.[Status] = 1 AND r.[RoleName] = 'SuperAdmin'")
            .Select(p => p.Id)
            .ToListAsync(cancellationToken);

        var profile = await db.StaffProfiles
            .Include(p => p.Roles)
            .Include(p => p.Sessions)
            .SingleOrDefaultAsync(p => p.Id == staffId, cancellationToken);

        if (profile is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffDetailDto>.Failure(StaffErrors.StaffNotFound);
        }

        if (activeSuperAdminIds.Contains(profile.Id) && activeSuperAdminIds.Distinct().Count() <= 1)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffDetailDto>.Failure(StaffErrors.LastSuperAdminProtected);
        }

        var previousStatus = profile.Status.ToString();
        profile.Status = StaffAccountStatus.Suspended;
        profile.SuspendedAtUtc = now;
        profile.SuspendedBy = actor.ActorId;
        profile.SuspensionReason = reason.Trim();
        profile.PermissionVersion++;
        profile.UpdatedAtUtc = now;

        foreach (var session in profile.Sessions.Where(s => s.RevokedAtUtc == null))
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = "AccountSuspended";
        }

        var suspendChallenges = await db.StaffMfaChallenges
            .Where(c => c.StaffProfileId == profile.Id && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);
        foreach (var challenge in suspendChallenges)
            challenge.ConsumedAtUtc = now;

        var pendingInvitations = await db.StaffInvitations
            .Where(i => i.InvitedByUserId == profile.UserId && i.AcceptedAtUtc == null && i.RevokedAtUtc == null)
            .ToListAsync(cancellationToken);
        foreach (var invitation in pendingInvitations)
        {
            invitation.RevokedAtUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.suspended",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason,
            BeforeValues: new Dictionary<string, object?> { ["status"] = previousStatus },
            AfterValues: new Dictionary<string, object?> { ["status"] = profile.Status.ToString() }),
            cancellationToken);

        var user = await users.FindByIdAsync(profile.UserId);
        return Result<StaffDetailDto>.Success(ToDetailDto(profile, user?.Email ?? string.Empty));
    }

    public async Task<Result<StaffDetailDto>> ReactivateAsync(
        Guid staffId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<StaffDetailDto>.Failure(StaffErrors.ReasonRequired);

        var now = timeProvider.GetUtcNow();
        var profile = await db.StaffProfiles
            .Include(p => p.Roles)
            .Include(p => p.Sessions)
            .SingleOrDefaultAsync(p => p.Id == staffId, cancellationToken);

        if (profile is null)
            return Result<StaffDetailDto>.Failure(StaffErrors.StaffNotFound);

        var previousStatus = profile.Status.ToString();
        profile.Status = profile.MfaEnrolled ? StaffAccountStatus.Active : StaffAccountStatus.PendingEnrollment;
        profile.SuspendedAtUtc = null;
        profile.SuspendedBy = null;
        profile.SuspensionReason = null;
        profile.UpdatedAtUtc = now;

        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.reactivated",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason,
            BeforeValues: new Dictionary<string, object?> { ["status"] = previousStatus },
            AfterValues: new Dictionary<string, object?> { ["status"] = profile.Status.ToString() }),
            cancellationToken);

        var user = await users.FindByIdAsync(profile.UserId);
        return Result<StaffDetailDto>.Success(ToDetailDto(profile, user?.Email ?? string.Empty));
    }

    public async Task<Result<Unit>> RevokeAllSessionsAsync(
        Guid staffId,
        string reason,
        StaffActorContext actor,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return Result<Unit>.Failure(StaffErrors.ReasonRequired);

        var now = timeProvider.GetUtcNow();
        var profile = await db.StaffProfiles.SingleOrDefaultAsync(p => p.Id == staffId, cancellationToken);
        if (profile is null)
            return Result<Unit>.Failure(StaffErrors.StaffNotFound);

        var revokedCount = await db.StaffSessions
            .Where(s => s.StaffProfileId == staffId && s.RevokedAtUtc == null)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(s => s.RevokedAtUtc, now)
                .SetProperty(s => s.RevocationReason, "AdminRevoked"), cancellationToken);

        profile.PermissionVersion++;
        profile.UpdatedAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.sessions_revoked",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: actor.ActorId,
            ActorDisplayName: actor.ActorDisplayName,
            StaffSessionId: actor.StaffSessionId,
            Reason: reason,
            AfterValues: new Dictionary<string, object?> { ["revokedSessions"] = revokedCount }),
            cancellationToken);

        return Result<Unit>.Success(Unit.Value);
    }

    private static Result<string[]> ValidateRoles(IReadOnlyList<string>? roles)
    {
        if (roles is null || roles.Count == 0)
            return Result<string[]>.Failure(StaffErrors.RolesRequired);

        var normalized = roles.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.Ordinal).ToArray();
        if (normalized.Length == 0)
            return Result<string[]>.Failure(StaffErrors.RolesRequired);

        if (normalized.Any(r => !StaffRoles.IsValid(r)))
            return Result<string[]>.Failure(StaffErrors.InvalidRole);

        return Result<string[]>.Success(normalized.Order(StringComparer.Ordinal).ToArray());
    }

    private static StaffDetailDto ToDetailDto(StaffProfile profile, string email)
    {
        var roles = profile.Roles.Select(r => r.RoleName).Order(StringComparer.Ordinal).ToArray();
        var sessions = profile.Sessions
            .OrderByDescending(s => s.CreatedAtUtc)
            .Take(25)
            .Select(s => new StaffSessionSummaryDto(
                s.Id, s.CreatedAtUtc, s.LastActivityAtUtc, s.MfaVerifiedAtUtc,
                s.AbsoluteExpiresAtUtc, s.RevokedAtUtc, s.RevocationReason, s.IpAddress, s.UserAgent))
            .ToArray();

        return new StaffDetailDto(
            profile.Id, profile.UserId, email, profile.DisplayName, profile.Status.ToString(),
            profile.MfaEnrolled, profile.PermissionVersion, roles, StaffRolePermissions.ResolvePermissions(roles),
            profile.CreatedAtUtc, profile.UpdatedAtUtc, profile.SuspendedAtUtc, profile.SuspendedBy,
            profile.SuspensionReason, sessions);
    }

    private static StaffInvitationDto ToInvitationDto(StaffInvitation invite, DateTimeOffset now, string? plainToken = null)
    {
        var roles = JsonSerializer.Deserialize<string[]>(invite.RolesJson) ?? [];
        var status = invite.AcceptedAtUtc.HasValue ? "Accepted"
            : invite.RevokedAtUtc.HasValue ? "Revoked"
            : invite.ExpiresAtUtc <= now ? "Expired"
            : "Pending";

        return new StaffInvitationDto(
            invite.Id, invite.Email, invite.DisplayName, roles, invite.InvitedByUserId,
            invite.CreatedAtUtc, invite.ExpiresAtUtc, invite.AcceptedAtUtc, invite.RevokedAtUtc, status, plainToken);
    }
}
