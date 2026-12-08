using System.ComponentModel.DataAnnotations;

namespace NorthStar.Api.Auth.Contracts;

public sealed record StaffLoginRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(128)] string Password);

public sealed record StaffChallengeRequest(
    [Required] Guid ChallengeId);

public sealed record StaffMfaCodeRequest(
    [Required] Guid ChallengeId,
    [Required, MaxLength(32)] string Code);

public sealed record StaffStepUpRequest(
    [Required, MaxLength(32)] string Code);

public sealed record AcceptStaffInvitationRequest(
    [Required, MaxLength(128)] string Token,
    [Required, MinLength(12), MaxLength(128)] string Password,
    [MaxLength(120)] string? DisplayName = null);

public sealed record CreateStaffInvitationRequest(
    [Required, EmailAddress, MaxLength(256)] string Email,
    [Required, MaxLength(120)] string DisplayName,
    [Required] IReadOnlyList<string> Roles);

public sealed record UpdateStaffRolesRequest(
    [Required] IReadOnlyList<string> Roles,
    [Required, MaxLength(500)] string Reason);

public sealed record StaffReasonRequest(
    [Required, MaxLength(500)] string Reason);
