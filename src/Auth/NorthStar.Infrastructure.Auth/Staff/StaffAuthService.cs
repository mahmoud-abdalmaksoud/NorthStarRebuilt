using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class StaffAuthService(
    AuthDbContext db,
    UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn,
    IDataProtectionProvider dataProtection,
    IOptions<StaffJwtOptions> staffOptions,
    TimeProvider timeProvider,
    IAuditWriter auditWriter,
    IStaffAccessTokenIssuer? tokenIssuer = null,
    IHostEnvironment? hostEnvironment = null) : IStaffAuthService
{
    private const string TotpProtectorPurpose = "NorthStar.Auth.StaffTotp.v1";
    private const int MaxChallengeAttempts = 5;
    private static readonly IdentityUser DummyUser = new();
    private static readonly ConditionalWeakTable<IPasswordHasher<IdentityUser>, string> DummyHashes = new();

    private readonly IDataProtector _protector = dataProtection.CreateProtector(TotpProtectorPurpose);
    private readonly StaffJwtOptions _options = staffOptions.Value;
    private bool IsMfaRequired => _options.RequireMfa || hostEnvironment?.IsDevelopment() != true;

    public async Task<Result<StaffLoginChallengeDto>> LoginAsync(
        string email,
        string password,
        string? ipAddress = null,
        string? userAgent = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password) || email.Length > 256 || password.Length > 128)
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvalidCredentials);

        var trimmedEmail = email.Trim();
        var user = await users.FindByEmailAsync(trimmedEmail);
        if (user is null)
        {
            VerifyDummyPassword(password);
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvalidCredentials);
        }

        var profile = await db.StaffProfiles
            .Include(p => p.Roles)
            .SingleOrDefaultAsync(p => p.UserId == user.Id, cancellationToken);
        if (profile is null)
        {
            VerifyDummyPassword(password);
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvalidCredentials);
        }

        if (profile.Status == StaffAccountStatus.Suspended)
        {
            VerifyDummyPassword(password);
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "staff.login_rejected",
                EntityType: "StaffProfile",
                EntityId: profile.Id.ToString("D"),
                Result: "Rejected",
                ActorId: user.Id,
                ActorDisplayName: profile.DisplayName,
                Reason: "AccountSuspended"), cancellationToken);
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.AccountSuspended);
        }

        var check = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        if (!check.Succeeded)
        {
            if (check.IsLockedOut || check.IsNotAllowed)
                VerifyDummyPassword(password);
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvalidCredentials);
        }

        var now = timeProvider.GetUtcNow();
        if (!IsMfaRequired)
        {
            if (profile.Status == StaffAccountStatus.PendingEnrollment)
            {
                profile.Status = StaffAccountStatus.Active;
                profile.UpdatedAtUtc = now;
            }

            var (session, refreshToken) = CreateSessionEntity(profile, now, ipAddress, userAgent);
            db.StaffSessions.Add(session);
            await db.SaveChangesAsync(cancellationToken);

            await auditWriter.WriteAsync(new AuditEntry(
                Action: "staff.login_succeeded",
                EntityType: "StaffProfile",
                EntityId: profile.Id.ToString("D"),
                Result: "Succeeded",
                ActorId: profile.UserId,
                ActorDisplayName: profile.DisplayName,
                StaffSessionId: session.Id.ToString("D"),
                Reason: "MfaDisabledInDevelopment"), cancellationToken);

            var envelope = BuildEnvelope(profile, user.Email ?? trimmedEmail, session, refreshToken);
            return Result<StaffLoginChallengeDto>.Success(new StaffLoginChallengeDto(
                session.Id,
                "Completed",
                envelope.AccessTokenExpiresAtUtc,
                profile.DisplayName,
                user.Email ?? trimmedEmail,
                DirectSession: envelope));
        }

        var purpose = profile.MfaEnrolled && !string.IsNullOrWhiteSpace(profile.TotpSecretProtected)
            ? StaffChallengePurpose.MfaVerify
            : StaffChallengePurpose.MfaEnroll;

        // Invalidate prior unconsumed challenges so attackers cannot stack fresh attempt budgets.
        var priorChallenges = await db.StaffMfaChallenges
            .Where(c => c.StaffProfileId == profile.Id && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .ToListAsync(cancellationToken);
        foreach (var prior in priorChallenges)
            prior.ConsumedAtUtc = now;

        var challenge = new StaffMfaChallenge
        {
            Id = Guid.CreateVersion7(),
            StaffProfileId = profile.Id,
            Purpose = purpose,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(Math.Clamp(_options.ChallengeExpirationMinutes, 2, 30)),
            AttemptCount = 0
        };

        db.StaffMfaChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken);

        return Result<StaffLoginChallengeDto>.Success(new StaffLoginChallengeDto(
            challenge.Id,
            purpose.ToString(),
            challenge.ExpiresAtUtc,
            profile.DisplayName,
            user.Email ?? trimmedEmail));
    }

    public async Task<Result<StaffMfaEnrollmentDto>> BeginMfaEnrollmentAsync(
        Guid challengeId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var challenge = await db.StaffMfaChallenges
            .Include(c => c.StaffProfile)
            .SingleOrDefaultAsync(c => c.Id == challengeId, cancellationToken);

        if (challenge is null ||
            challenge.ConsumedAtUtc.HasValue ||
            challenge.ExpiresAtUtc <= now ||
            challenge.Purpose != StaffChallengePurpose.MfaEnroll ||
            challenge.StaffProfile.Status == StaffAccountStatus.Suspended)
        {
            return Result<StaffMfaEnrollmentDto>.Failure(StaffErrors.ChallengeInvalid);
        }

        var user = await users.FindByIdAsync(challenge.StaffProfile.UserId);
        if (user is null)
            return Result<StaffMfaEnrollmentDto>.Failure(StaffErrors.ChallengeInvalid);

        string secret;
        if (!string.IsNullOrWhiteSpace(challenge.PendingTotpSecretProtected))
        {
            secret = _protector.Unprotect(challenge.PendingTotpSecretProtected);
        }
        else
        {
            secret = TotpService.GenerateBase32Secret();
            challenge.PendingTotpSecretProtected = _protector.Protect(secret);
            await db.SaveChangesAsync(cancellationToken);
        }

        var otpUri = TotpService.BuildOtpAuthUri("NorthStar Admin", user.Email ?? challenge.StaffProfile.DisplayName, secret);
        return Result<StaffMfaEnrollmentDto>.Success(new StaffMfaEnrollmentDto(
            challenge.Id,
            secret,
            otpUri,
            challenge.ExpiresAtUtc));
    }

    public async Task<Result<StaffSessionEnvelope>> ConfirmMfaEnrollmentAsync(
        Guid challengeId,
        string code,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var challenge = await db.StaffMfaChallenges
            .Include(c => c.StaffProfile)
            .ThenInclude(p => p.Roles)
            .SingleOrDefaultAsync(c => c.Id == challengeId, cancellationToken);

        if (challenge is null ||
            challenge.ConsumedAtUtc.HasValue ||
            challenge.ExpiresAtUtc <= now ||
            challenge.Purpose != StaffChallengePurpose.MfaEnroll ||
            string.IsNullOrWhiteSpace(challenge.PendingTotpSecretProtected) ||
            challenge.StaffProfile.MfaEnrolled ||
            challenge.StaffProfile.Status == StaffAccountStatus.Suspended)
        {
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.ChallengeInvalid);
        }

        if (challenge.AttemptCount >= MaxChallengeAttempts)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.TooManyMfaAttempts);

        var user = await users.FindByIdAsync(challenge.StaffProfile.UserId);
        if (user is null)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.ChallengeInvalid);
        if (await users.IsLockedOutAsync(user))
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.TooManyMfaAttempts);

        var secret = _protector.Unprotect(challenge.PendingTotpSecretProtected);
        if (!TotpService.VerifyCode(secret, code, now))
        {
            challenge.AttemptCount++;
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(
                challenge.AttemptCount >= MaxChallengeAttempts || await users.IsLockedOutAsync(user)
                    ? StaffErrors.TooManyMfaAttempts
                    : StaffErrors.InvalidMfaCode);
        }

        await users.ResetAccessFailedCountAsync(user);

        var profile = challenge.StaffProfile;
        profile.TotpSecretProtected = _protector.Protect(secret);
        profile.MfaEnrolled = true;
        profile.Status = StaffAccountStatus.Active;
        profile.UpdatedAtUtc = now;
        challenge.ConsumedAtUtc = now;
        challenge.PendingTotpSecretProtected = null;

        // Replace recovery codes atomically
        var existingCodes = await db.StaffRecoveryCodes
            .Where(rc => rc.StaffProfileId == profile.Id)
            .ToListAsync(cancellationToken);
        if (existingCodes.Count > 0)
            db.StaffRecoveryCodes.RemoveRange(existingCodes);

        var plainRecoveryCodes = TotpService.GenerateRecoveryCodes(8);
        foreach (var rc in plainRecoveryCodes)
        {
            db.StaffRecoveryCodes.Add(new StaffRecoveryCode
            {
                Id = Guid.CreateVersion7(),
                StaffProfileId = profile.Id,
                CodeHash = TotpService.HashRecoveryCode(rc),
                CreatedAtUtc = now
            });
        }

        var (session, refreshToken) = CreateSessionEntity(profile, now, ipAddress, userAgent);
        db.StaffSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.mfa_enrolled",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: profile.UserId,
            ActorDisplayName: profile.DisplayName,
            StaffSessionId: session.Id.ToString("D")), cancellationToken);

        return Result<StaffSessionEnvelope>.Success(BuildEnvelope(profile, user.Email ?? string.Empty, session, refreshToken, plainRecoveryCodes));
    }

    public async Task<Result<StaffSessionEnvelope>> VerifyMfaAsync(
        Guid challengeId,
        string code,
        string? ipAddress,
        string? userAgent,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var challenge = await db.StaffMfaChallenges
            .Include(c => c.StaffProfile)
            .ThenInclude(p => p.Roles)
            .SingleOrDefaultAsync(c => c.Id == challengeId, cancellationToken);

        if (challenge is null ||
            challenge.ConsumedAtUtc.HasValue ||
            challenge.ExpiresAtUtc <= now ||
            challenge.Purpose != StaffChallengePurpose.MfaVerify ||
            challenge.StaffProfile.Status != StaffAccountStatus.Active ||
            !challenge.StaffProfile.MfaEnrolled ||
            string.IsNullOrWhiteSpace(challenge.StaffProfile.TotpSecretProtected))
        {
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.ChallengeInvalid);
        }

        if (challenge.AttemptCount >= MaxChallengeAttempts)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.TooManyMfaAttempts);

        var profile = challenge.StaffProfile;
        var user = await users.FindByIdAsync(profile.UserId);
        if (user is null)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.ChallengeInvalid);
        if (await users.IsLockedOutAsync(user))
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.TooManyMfaAttempts);

        var secret = _protector.Unprotect(profile.TotpSecretProtected!);
        var verifiedByRecovery = false;
        var verified = TotpService.VerifyCode(secret, code, now);

        if (!verified && !string.IsNullOrWhiteSpace(code))
        {
            var candidateHash = TotpService.HashRecoveryCode(code);
            var unusedCodes = await db.StaffRecoveryCodes
                .Where(rc => rc.StaffProfileId == profile.Id && rc.UsedAtUtc == null)
                .ToListAsync(cancellationToken);
            var matched = unusedCodes.FirstOrDefault(rc => CryptographicOperations.FixedTimeEquals(rc.CodeHash, candidateHash));
            if (matched is not null)
            {
                matched.UsedAtUtc = now;
                verified = true;
                verifiedByRecovery = true;
            }
        }

        if (!verified)
        {
            challenge.AttemptCount++;
            await users.AccessFailedAsync(user);
            await db.SaveChangesAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(
                challenge.AttemptCount >= MaxChallengeAttempts || await users.IsLockedOutAsync(user)
                    ? StaffErrors.TooManyMfaAttempts
                    : StaffErrors.InvalidMfaCode);
        }

        await users.ResetAccessFailedCountAsync(user);

        challenge.ConsumedAtUtc = now;
        var (session, refreshToken) = CreateSessionEntity(profile, now, ipAddress, userAgent);
        db.StaffSessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: verifiedByRecovery ? "staff.signed_in_recovery_code" : "staff.signed_in",
            EntityType: "StaffSession",
            EntityId: session.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: profile.UserId,
            ActorDisplayName: profile.DisplayName,
            StaffSessionId: session.Id.ToString("D")), cancellationToken);

        return Result<StaffSessionEnvelope>.Success(BuildEnvelope(profile, user.Email ?? string.Empty, session, refreshToken));
    }

    public async Task<Result<StaffSessionEnvelope>> RefreshAsync(
        string refreshToken,
        CancellationToken cancellationToken = default)
    {
        var tokenHash = RefreshTokenSecret.HashPresentedToken(refreshToken);
        if (tokenHash is null)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);

        var now = timeProvider.GetUtcNow();
        var idleLimit = TimeSpan.FromMinutes(Math.Clamp(_options.IdleTimeoutMinutes, 5, 240));

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var session = await db.StaffSessions
            .FromSqlInterpolated($"SELECT * FROM [auth].[StaffSessions] WITH (UPDLOCK, HOLDLOCK) WHERE [RefreshTokenHash] = {tokenHash}")
            .SingleOrDefaultAsync(cancellationToken);

        if (session is null || session.RevokedAtUtc.HasValue)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);
        }

        if (session.AbsoluteExpiresAtUtc <= now || session.LastActivityAtUtc.Add(idleLimit) <= now)
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = session.AbsoluteExpiresAtUtc <= now ? "AbsoluteTimeout" : "IdleTimeout";
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);
        }

        var profile = await db.StaffProfiles
            .Include(p => p.Roles)
            .SingleOrDefaultAsync(p => p.Id == session.StaffProfileId, cancellationToken);

        if (profile is null ||
            profile.Status != StaffAccountStatus.Active ||
            (IsMfaRequired && !profile.MfaEnrolled) ||
            profile.PermissionVersion != session.PermissionVersion)
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = "ProfileOrPermissionChanged";
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);
        }

        var user = await users.FindByIdAsync(profile.UserId);
        if (user is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);
        }

        // Rotate refresh token WITHOUT extending LastActivityAtUtc (passive renewal never extends idle timeout!)
        var nextToken = RefreshTokenSecret.Generate();
        var nextHash = RefreshTokenSecret.Hash(nextToken);
        session.RefreshTokenHash = nextHash;
        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return Result<StaffSessionEnvelope>.Success(BuildEnvelope(profile, user.Email ?? string.Empty, session, nextToken));
    }

    public async Task<Result<StaffSessionEnvelope>> StepUpMfaAsync(
        string userId,
        Guid sessionId,
        string code,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var session = await db.StaffSessions
            .Include(s => s.StaffProfile)
            .ThenInclude(p => p.Roles)
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is null || session.RevokedAtUtc.HasValue || session.AbsoluteExpiresAtUtc <= now)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);

        var profile = session.StaffProfile;
        if (profile.Status != StaffAccountStatus.Active || !profile.MfaEnrolled || string.IsNullOrWhiteSpace(profile.TotpSecretProtected))
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);

        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.SessionInvalid);
        if (await users.IsLockedOutAsync(user))
            return Result<StaffSessionEnvelope>.Failure(StaffErrors.TooManyMfaAttempts);

        var secret = _protector.Unprotect(profile.TotpSecretProtected);
        if (!TotpService.VerifyCode(secret, code, now))
        {
            await users.AccessFailedAsync(user);
            return Result<StaffSessionEnvelope>.Failure(
                await users.IsLockedOutAsync(user) ? StaffErrors.TooManyMfaAttempts : StaffErrors.InvalidMfaCode);
        }

        await users.ResetAccessFailedCountAsync(user);

        var nextToken = RefreshTokenSecret.Generate();
        var nextHash = RefreshTokenSecret.Hash(nextToken);
        session.RefreshTokenHash = nextHash;
        session.MfaVerifiedAtUtc = now;
        session.LastActivityAtUtc = now;
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.step_up_mfa",
            EntityType: "StaffSession",
            EntityId: session.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: profile.UserId,
            ActorDisplayName: profile.DisplayName,
            StaffSessionId: session.Id.ToString("D")), cancellationToken);

        return Result<StaffSessionEnvelope>.Success(BuildEnvelope(profile, user.Email ?? string.Empty, session, nextToken));
    }

    public async Task<Result<StaffCurrentSessionDto>> GetCurrentSessionAsync(
        string userId,
        Guid sessionId,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var session = await db.StaffSessions
            .AsNoTracking()
            .Include(s => s.StaffProfile)
            .ThenInclude(p => p.Roles)
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is null || session.RevokedAtUtc.HasValue || session.AbsoluteExpiresAtUtc <= now)
            return Result<StaffCurrentSessionDto>.Failure(StaffErrors.SessionInvalid);

        var user = await users.FindByIdAsync(userId);
        if (user is null)
            return Result<StaffCurrentSessionDto>.Failure(StaffErrors.SessionInvalid);

        return Result<StaffCurrentSessionDto>.Success(BuildCurrentSessionDto(session.StaffProfile, user.Email ?? string.Empty, session));
    }

    public async Task<Result<Unit>> LogoutAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var session = await db.StaffSessions
            .Include(s => s.StaffProfile)
            .SingleOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId, cancellationToken);

        if (session is not null && !session.RevokedAtUtc.HasValue)
        {
            session.RevokedAtUtc = now;
            session.RevocationReason = "UserLogout";
            await db.SaveChangesAsync(cancellationToken);

            await auditWriter.WriteAsync(new AuditEntry(
                Action: "staff.signed_out",
                EntityType: "StaffSession",
                EntityId: session.Id.ToString("D"),
                Result: "Succeeded",
                ActorId: userId,
                ActorDisplayName: session.StaffProfile.DisplayName,
                StaffSessionId: session.Id.ToString("D")), cancellationToken);
        }

        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<Unit>> LogoutAllAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var profile = await db.StaffProfiles
            .SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken);
        if (profile is null)
            return Result<Unit>.Success(Unit.Value);

        await db.StaffSessions
            .Where(s => s.StaffProfileId == profile.Id && s.RevokedAtUtc == null)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(s => s.RevokedAtUtc, now)
                .SetProperty(s => s.RevocationReason, "UserLogoutAll"), cancellationToken);

        await db.StaffMfaChallenges
            .Where(c => c.StaffProfileId == profile.Id && c.ConsumedAtUtc == null && c.ExpiresAtUtc > now)
            .ExecuteUpdateAsync(updates => updates
                .SetProperty(c => c.ConsumedAtUtc, now), cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.signed_out_all",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: userId,
            ActorDisplayName: profile.DisplayName,
            StaffSessionId: sessionId.ToString("D")), cancellationToken);

        return Result<Unit>.Success(Unit.Value);
    }

    public async Task<Result<StaffLoginChallengeDto>> AcceptInvitationAsync(
        string token,
        string password,
        string? displayName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(password))
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvitationInvalid);

        var tokenHash = RefreshTokenSecret.HashPresentedToken(token.Trim());
        if (tokenHash is null)
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvitationInvalid);

        var now = timeProvider.GetUtcNow();
        var invitation = await db.StaffInvitations
            .SingleOrDefaultAsync(i => i.TokenHash == tokenHash, cancellationToken);

        if (invitation is null || invitation.AcceptedAtUtc.HasValue || invitation.RevokedAtUtc.HasValue || invitation.ExpiresAtUtc <= now)
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvitationInvalid);

        // Verify the inviting staff member is still active and authorized to manage staff accounts.
        var inviter = await db.StaffProfiles
            .Include(p => p.Roles)
            .SingleOrDefaultAsync(p => p.UserId == invitation.InvitedByUserId, cancellationToken);
        if (inviter is null ||
            inviter.Status != StaffAccountStatus.Active ||
            !StaffRolePermissions.ResolvePermissions(inviter.Roles.Select(r => r.RoleName))
                .Contains(AdminPermissions.StaffManage, StringComparer.Ordinal))
        {
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvitationInvalid);
        }

        var roles = JsonSerializer.Deserialize<string[]>(invitation.RolesJson) ?? [];
        var validRoles = roles.Where(StaffRoles.IsValid).Distinct(StringComparer.Ordinal).ToArray();
        if (validRoles.Length == 0)
            return Result<StaffLoginChallengeDto>.Failure(StaffErrors.InvalidRole);

        var existingUser = await users.FindByEmailAsync(invitation.Email);
        if (existingUser is not null)
            return Result<StaffLoginChallengeDto>.Failure(AuthErrors.EmailConflict);

        var user = IdentityAccountCreation.NewUser(invitation.Email);
        var createResult = await users.CreateAsync(user, password);
        if (!createResult.Succeeded)
        {
            if (createResult.Errors.Any(e => e.Code.StartsWith("Password", StringComparison.Ordinal)))
                return Result<StaffLoginChallengeDto>.Failure(AuthErrors.InvalidPassword);
            return Result<StaffLoginChallengeDto>.Failure(AuthErrors.EmailConflict);
        }

        var effectiveName = string.IsNullOrWhiteSpace(displayName) ? invitation.DisplayName : displayName.Trim();
        var profile = new StaffProfile
        {
            Id = Guid.CreateVersion7(),
            UserId = user.Id,
            DisplayName = effectiveName.Length > 120 ? effectiveName[..120] : effectiveName,
            Status = StaffAccountStatus.PendingEnrollment,
            MfaEnrolled = false,
            PermissionVersion = 1,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        foreach (var role in validRoles)
        {
            profile.Roles.Add(new StaffRoleAssignment
            {
                StaffProfileId = profile.Id,
                RoleName = role,
                AssignedAtUtc = now,
                AssignedBy = invitation.InvitedByUserId
            });
        }

        var challenge = new StaffMfaChallenge
        {
            Id = Guid.CreateVersion7(),
            StaffProfileId = profile.Id,
            Purpose = StaffChallengePurpose.MfaEnroll,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(Math.Clamp(_options.ChallengeExpirationMinutes, 2, 30)),
            AttemptCount = 0
        };

        invitation.AcceptedAtUtc = now;
        db.StaffProfiles.Add(profile);
        db.StaffMfaChallenges.Add(challenge);
        await db.SaveChangesAsync(cancellationToken);

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "staff.invitation_accepted",
            EntityType: "StaffProfile",
            EntityId: profile.Id.ToString("D"),
            Result: "Succeeded",
            ActorId: user.Id,
            ActorDisplayName: profile.DisplayName,
            AfterValues: new Dictionary<string, object?>
            {
                ["roles"] = validRoles,
                ["invitationId"] = invitation.Id.ToString("D")
            }), cancellationToken);

        return Result<StaffLoginChallengeDto>.Success(new StaffLoginChallengeDto(
            challenge.Id,
            challenge.Purpose.ToString(),
            challenge.ExpiresAtUtc,
            profile.DisplayName,
            invitation.Email));
    }

    private (StaffSession Session, string RefreshToken) CreateSessionEntity(
        StaffProfile profile,
        DateTimeOffset now,
        string? ipAddress,
        string? userAgent)
    {
        var token = RefreshTokenSecret.Generate();
        var hash = RefreshTokenSecret.Hash(token);
        var session = new StaffSession
        {
            Id = Guid.CreateVersion7(),
            StaffProfileId = profile.Id,
            UserId = profile.UserId,
            RefreshTokenHash = hash,
            PermissionVersion = profile.PermissionVersion,
            CreatedAtUtc = now,
            LastActivityAtUtc = now,
            MfaVerifiedAtUtc = now,
            AbsoluteExpiresAtUtc = now.AddHours(Math.Clamp(_options.AbsoluteTimeoutHours, 1, 24)),
            IpAddress = ipAddress is { Length: > 64 } ? ipAddress[..64] : ipAddress,
            UserAgent = userAgent is { Length: > 300 } ? userAgent[..300] : userAgent
        };
        return (session, token);
    }

    private StaffSessionEnvelope BuildEnvelope(
        StaffProfile profile,
        string email,
        StaffSession session,
        string refreshToken,
        IReadOnlyList<string>? recoveryCodes = null)
    {
        var roles = profile.Roles.Select(r => r.RoleName).Order(StringComparer.Ordinal).ToArray();
        var issuer = tokenIssuer ?? throw new InvalidOperationException("Staff access token issuance is not configured.");
        var (accessToken, accessExpiresAt) = issuer.Issue(
            profile.UserId,
            email,
            profile.DisplayName,
            session.Id,
            profile.PermissionVersion,
            session.MfaVerifiedAtUtc,
            roles);

        var sessionDto = BuildCurrentSessionDto(profile, email, session);
        return new StaffSessionEnvelope(
            accessToken,
            accessExpiresAt,
            refreshToken,
            session.AbsoluteExpiresAtUtc,
            sessionDto,
            recoveryCodes);
    }

    private StaffCurrentSessionDto BuildCurrentSessionDto(StaffProfile profile, string email, StaffSession session)
    {
        var roles = profile.Roles.Select(r => r.RoleName).Order(StringComparer.Ordinal).ToArray();
        var permissions = StaffRolePermissions.ResolvePermissions(roles);
        var idleLimit = TimeSpan.FromMinutes(Math.Clamp(_options.IdleTimeoutMinutes, 5, 240));
        var idleExpiry = session.LastActivityAtUtc.Add(idleLimit);
        if (idleExpiry > session.AbsoluteExpiresAtUtc)
            idleExpiry = session.AbsoluteExpiresAtUtc;

        return new StaffCurrentSessionDto(
            profile.Id,
            profile.UserId,
            email,
            profile.DisplayName,
            roles,
            permissions,
            session.Id,
            profile.PermissionVersion,
            session.MfaVerifiedAtUtc,
            idleExpiry,
            session.AbsoluteExpiresAtUtc,
            IsMfaRequired);
    }

    private void VerifyDummyPassword(string password)
    {
        var dummyHash = DummyHashes.GetValue(
            users.PasswordHasher,
            static hasher => hasher.HashPassword(DummyUser, Guid.NewGuid().ToString("N")));
        users.PasswordHasher.VerifyHashedPassword(DummyUser, dummyHash, password);
    }
}
