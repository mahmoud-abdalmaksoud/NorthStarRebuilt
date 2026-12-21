using System.Text.Json.Serialization;
using NorthStar.Application.Common;

namespace NorthStar.Application.Auth.Staff;

public enum StaffAccountStatus
{
    Active = 1,
    Suspended = 2,
    PendingEnrollment = 3
}

public enum StaffChallengePurpose
{
    MfaVerify = 1,
    MfaEnroll = 2
}

public enum CustomerAccountStatus
{
    Active = 1,
    Suspended = 2
}

public sealed record StaffLoginChallengeDto(
    Guid ChallengeId,
    string Purpose,
    DateTimeOffset ExpiresAtUtc,
    string DisplayName,
    string Email,
    StaffPublicAuthResponse? Auth = null,
    [property: JsonIgnore] StaffSessionEnvelope? DirectSession = null);

public sealed record StaffMfaEnrollmentDto(
    Guid ChallengeId,
    string ManualSecret,
    string OtpAuthUri,
    DateTimeOffset ExpiresAtUtc);

public sealed record StaffCurrentSessionDto(
    Guid StaffId,
    string UserId,
    string Email,
    string DisplayName,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    Guid SessionId,
    int PermissionVersion,
    DateTimeOffset MfaVerifiedAtUtc,
    DateTimeOffset IdleExpiresAtUtc,
    DateTimeOffset AbsoluteExpiresAtUtc,
    bool MfaRequired = true);

public sealed record StaffSessionEnvelope(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAtUtc,
    StaffCurrentSessionDto Session,
    IReadOnlyList<string>? RecoveryCodes = null);

public sealed record StaffPublicAuthResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAtUtc,
    StaffCurrentSessionDto Session,
    IReadOnlyList<string>? RecoveryCodes = null);

public sealed record StaffSummaryDto(
    Guid Id,
    string UserId,
    string Email,
    string DisplayName,
    string Status,
    bool MfaEnrolled,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    int ActiveSessionCount,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? LastActivityAtUtc);

public sealed record StaffSessionSummaryDto(
    Guid SessionId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset LastActivityAtUtc,
    DateTimeOffset MfaVerifiedAtUtc,
    DateTimeOffset AbsoluteExpiresAtUtc,
    DateTimeOffset? RevokedAtUtc,
    string? RevocationReason,
    string? IpAddress,
    string? UserAgent);

public sealed record StaffInvitationDto(
    Guid Id,
    string Email,
    string DisplayName,
    IReadOnlyList<string> Roles,
    string InvitedByUserId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? AcceptedAtUtc,
    DateTimeOffset? RevokedAtUtc,
    string Status,
    string? PlainInviteToken = null);

public sealed record StaffDetailDto(
    Guid Id,
    string UserId,
    string Email,
    string DisplayName,
    string Status,
    bool MfaEnrolled,
    int PermissionVersion,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    DateTimeOffset? SuspendedAtUtc,
    string? SuspendedBy,
    string? SuspensionReason,
    IReadOnlyList<StaffSessionSummaryDto> Sessions);

public sealed record StaffPagedResult(
    IReadOnlyList<StaffSummaryDto> Items,
    IReadOnlyList<StaffInvitationDto> PendingInvitations,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record StaffRoleDefinitionDto(string Role, IReadOnlyList<string> Permissions);

public sealed record StaffSessionValidationResult(
    bool IsValid,
    Guid StaffId,
    string UserId,
    string DisplayName,
    Guid SessionId,
    int PermissionVersion,
    DateTimeOffset MfaVerifiedAtUtc,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string> Permissions,
    string? FailureReason = null);

public sealed record CustomerDirectoryRecord(
    string UserId,
    string Email,
    string? FullName,
    DateTimeOffset? RegisteredAtUtc,
    bool IsRegistrationDateUnknown,
    string Status,
    DateTimeOffset? SuspendedAtUtc,
    string? SuspensionReason);

public sealed record CustomerStatusHistoryRecord(
    Guid Id,
    string PreviousStatus,
    string NewStatus,
    string Reason,
    string ActorId,
    DateTimeOffset OccurredAtUtc);

public sealed record CustomerDirectoryPage(
    IReadOnlyList<CustomerDirectoryRecord> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record CustomerDetailRecord(
    string UserId,
    string Email,
    string? FullName,
    DateTimeOffset? RegisteredAtUtc,
    bool IsRegistrationDateUnknown,
    string Status,
    DateTimeOffset? SuspendedAtUtc,
    string? SuspendedBy,
    string? SuspensionReason,
    string Version,
    IReadOnlyList<CustomerStatusHistoryRecord> StatusHistory);

public sealed record CustomerDirectoryFilter(
    string? Search = null,
    string? Status = null,
    DateTimeOffset? RegisteredFromUtc = null,
    DateTimeOffset? RegisteredToUtc = null,
    int Page = 1,
    int PageSize = 20);

public sealed record CustomerMetricsSnapshot(
    int TotalCustomers,
    int ActiveCustomers,
    int SuspendedCustomers,
    int RegisteredInPeriod,
    int UnknownRegistrationDateCount,
    IReadOnlyList<CustomerDirectoryRecord> RecentlyRegistered);

public sealed record StaffActorContext(string ActorId, string? ActorDisplayName, string? StaffSessionId);

public interface IStaffAccessTokenIssuer
{
    (string Token, DateTimeOffset ExpiresAtUtc) Issue(
        string userId,
        string email,
        string displayName,
        Guid sessionId,
        int permissionVersion,
        DateTimeOffset mfaVerifiedAtUtc,
        IReadOnlyCollection<string> roles);
}

public interface IStaffSessionValidator
{
    Task<StaffSessionValidationResult> ValidateAsync(
        string userId,
        Guid sessionId,
        int tokenPermissionVersion,
        bool isBackgroundPoll,
        CancellationToken cancellationToken = default);
}

public interface ICustomerAccessValidator
{
    Task<bool> IsSuspendedAsync(string userId, CancellationToken cancellationToken = default);
}

public interface IStaffAuthService
{
    Task<Result<StaffLoginChallengeDto>> LoginAsync(string email, string password, string? ipAddress = null, string? userAgent = null, CancellationToken cancellationToken = default);
    Task<Result<StaffMfaEnrollmentDto>> BeginMfaEnrollmentAsync(Guid challengeId, CancellationToken cancellationToken = default);
    Task<Result<StaffSessionEnvelope>> ConfirmMfaEnrollmentAsync(Guid challengeId, string code, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
    Task<Result<StaffSessionEnvelope>> VerifyMfaAsync(Guid challengeId, string code, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);
    Task<Result<StaffSessionEnvelope>> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);
    Task<Result<StaffSessionEnvelope>> StepUpMfaAsync(string userId, Guid sessionId, string code, CancellationToken cancellationToken = default);
    Task<Result<StaffCurrentSessionDto>> GetCurrentSessionAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default);
    Task<Result<MediatR.Unit>> LogoutAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default);
    Task<Result<MediatR.Unit>> LogoutAllAsync(string userId, Guid sessionId, CancellationToken cancellationToken = default);
    Task<Result<StaffLoginChallengeDto>> AcceptInvitationAsync(string token, string password, string? displayName, CancellationToken cancellationToken = default);
}

public interface IStaffManagementService
{
    Task<Result<StaffPagedResult>> ListAsync(string? search, string? role, string? status, int page, int pageSize, CancellationToken cancellationToken = default);
    Task<Result<StaffDetailDto>> GetByIdAsync(Guid staffId, CancellationToken cancellationToken = default);
    IReadOnlyList<StaffRoleDefinitionDto> GetRoleDefinitions();
    Task<Result<StaffInvitationDto>> CreateInvitationAsync(string email, string displayName, IReadOnlyList<string> roles, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<StaffInvitationDto>> ResendInvitationAsync(Guid invitationId, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<MediatR.Unit>> RevokeInvitationAsync(Guid invitationId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<StaffDetailDto>> UpdateRolesAsync(Guid staffId, IReadOnlyList<string> roles, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<StaffDetailDto>> SuspendAsync(Guid staffId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<StaffDetailDto>> ReactivateAsync(Guid staffId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<MediatR.Unit>> RevokeAllSessionsAsync(Guid staffId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default);
}

public interface ICustomerDirectoryService
{
    Task<CustomerDirectoryPage> SearchAsync(CustomerDirectoryFilter filter, CancellationToken cancellationToken = default);
    Task<CustomerDetailRecord?> GetByIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> FindMatchingCustomerIdsAsync(string searchTerm, int maxResults = 200, CancellationToken cancellationToken = default);
    Task<IReadOnlyDictionary<string, CustomerDirectoryRecord>> GetByIdsAsync(IReadOnlyCollection<string> userIds, CancellationToken cancellationToken = default);
    Task<CustomerMetricsSnapshot> GetMetricsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int recentLimit = 5, CancellationToken cancellationToken = default);
    Task<Result<CustomerDetailRecord>> SuspendAsync(string userId, string reason, string? expectedVersion, StaffActorContext actor, CancellationToken cancellationToken = default);
    Task<Result<CustomerDetailRecord>> ReactivateAsync(string userId, string reason, string? expectedVersion, StaffActorContext actor, CancellationToken cancellationToken = default);
}

public interface IStaffInvitationEmailSender
{
    bool IsConfigured { get; }
    Task SendInvitationAsync(string email, string displayName, string inviteToken, DateTimeOffset expiresAtUtc, CancellationToken cancellationToken = default);
}
