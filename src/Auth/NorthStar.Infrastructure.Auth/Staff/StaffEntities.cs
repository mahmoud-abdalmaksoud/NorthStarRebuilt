using NorthStar.Application.Auth.Staff;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class StaffProfile
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public StaffAccountStatus Status { get; set; } = StaffAccountStatus.PendingEnrollment;
    public bool MfaEnrolled { get; set; }
    public string? TotpSecretProtected { get; set; }
    public int PermissionVersion { get; set; } = 1;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public DateTimeOffset? SuspendedAtUtc { get; set; }
    public string? SuspendedBy { get; set; }
    public string? SuspensionReason { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public ICollection<StaffRoleAssignment> Roles { get; set; } = [];
    public ICollection<StaffRecoveryCode> RecoveryCodes { get; set; } = [];
    public ICollection<StaffSession> Sessions { get; set; } = [];
}

internal sealed class StaffRoleAssignment
{
    public Guid StaffProfileId { get; set; }
    public string RoleName { get; set; } = string.Empty;
    public DateTimeOffset AssignedAtUtc { get; set; }
    public string AssignedBy { get; set; } = string.Empty;
    public StaffProfile StaffProfile { get; set; } = null!;
}

internal sealed class StaffRecoveryCode
{
    public Guid Id { get; set; }
    public Guid StaffProfileId { get; set; }
    public byte[] CodeHash { get; set; } = [];
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? UsedAtUtc { get; set; }
    public StaffProfile StaffProfile { get; set; } = null!;
}

internal sealed class StaffSession
{
    public Guid Id { get; set; }
    public Guid StaffProfileId { get; set; }
    public string UserId { get; set; } = string.Empty;
    public byte[] RefreshTokenHash { get; set; } = [];
    public int PermissionVersion { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset LastActivityAtUtc { get; set; }
    public DateTimeOffset MfaVerifiedAtUtc { get; set; }
    public DateTimeOffset AbsoluteExpiresAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
    public string? RevocationReason { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }
    public byte[] RowVersion { get; set; } = [];
    public StaffProfile StaffProfile { get; set; } = null!;
}

internal sealed class StaffMfaChallenge
{
    public Guid Id { get; set; }
    public Guid StaffProfileId { get; set; }
    public StaffChallengePurpose Purpose { get; set; }
    public string? PendingTotpSecretProtected { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? ConsumedAtUtc { get; set; }
    public int AttemptCount { get; set; }
    public StaffProfile StaffProfile { get; set; } = null!;
}

internal sealed class StaffInvitation
{
    public Guid Id { get; set; }
    public string Email { get; set; } = string.Empty;
    public string NormalizedEmail { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string RolesJson { get; set; } = "[]";
    public byte[] TokenHash { get; set; } = [];
    public string InvitedByUserId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ExpiresAtUtc { get; set; }
    public DateTimeOffset? AcceptedAtUtc { get; set; }
    public DateTimeOffset? RevokedAtUtc { get; set; }
}

internal sealed class CustomerProfile
{
    public string UserId { get; set; } = string.Empty;
    public string? FullName { get; set; }
    public DateTimeOffset? RegisteredAtUtc { get; set; }
    public CustomerAccountStatus Status { get; set; } = CustomerAccountStatus.Active;
    public DateTimeOffset? SuspendedAtUtc { get; set; }
    public string? SuspendedBy { get; set; }
    public string? SuspensionReason { get; set; }
    public DateTimeOffset UpdatedAtUtc { get; set; }
    public byte[] RowVersion { get; set; } = [];
}

internal sealed class CustomerStatusHistory
{
    public Guid Id { get; set; }
    public string UserId { get; set; } = string.Empty;
    public CustomerAccountStatus PreviousStatus { get; set; }
    public CustomerAccountStatus NewStatus { get; set; }
    public string Reason { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; set; }
}
