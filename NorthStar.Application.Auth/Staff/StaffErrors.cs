using NorthStar.Application.Common;

namespace NorthStar.Application.Auth.Staff;

public static class StaffErrors
{
    public static Error InvalidCredentials { get; } = new("auth.invalid_credentials", "The staff email or password is incorrect.", ErrorKind.Unauthorized);
    public static Error AccountSuspended { get; } = new("auth.account_suspended", "This account is suspended and cannot sign in.", ErrorKind.Forbidden);
    public static Error ChallengeInvalid { get; } = new("auth.challenge_invalid", "The verification challenge is invalid or expired. Sign in again.", ErrorKind.Unauthorized);
    public static Error InvalidMfaCode { get; } = new("auth.invalid_mfa_code", "The authenticator or recovery code is invalid.", ErrorKind.Unauthorized, "Code");
    public static Error TooManyMfaAttempts { get; } = new("auth.mfa_attempts_exceeded", "Too many verification attempts. Sign in again.", ErrorKind.Unauthorized);
    public static Error SessionInvalid { get; } = new("auth.staff_session_invalid", "Your administrative session has expired or been revoked. Sign in again.", ErrorKind.Unauthorized);
    public static Error FreshMfaRequired { get; } = new("auth.fresh_mfa_required", "Confirm your authenticator code to perform this sensitive action.", ErrorKind.Forbidden);
    public static Error CsrfValidationFailed { get; } = new("auth.csrf_validation_failed", "Cross-site session request rejected.", ErrorKind.Forbidden);
    public static Error StaffNotFound { get; } = new("auth.staff_not_found", "Staff member was not found.", ErrorKind.NotFound);
    public static Error CustomerNotFound { get; } = new("auth.customer_not_found", "Customer account was not found.", ErrorKind.NotFound);
    public static Error InvalidRole { get; } = new("auth.invalid_staff_role", "One or more requested staff roles are invalid.", ErrorKind.Validation, "Roles");
    public static Error RolesRequired { get; } = new("auth.roles_required", "Assign at least one predefined staff role.", ErrorKind.Validation, "Roles");
    public static Error ReasonRequired { get; } = new("auth.reason_required", "Provide a reason for this administrative action.", ErrorKind.Validation, "Reason");
    public static Error LastSuperAdminProtected { get; } = Error.Conflict("auth.last_super_admin_protected", "At least one active SuperAdmin account must remain.");
    public static Error InvitationNotFound { get; } = new("auth.invitation_not_found", "Staff invitation was not found.", ErrorKind.NotFound);
    public static Error InvitationInvalid { get; } = new("auth.invitation_invalid", "The invitation link is invalid, expired, or already used.", ErrorKind.Validation, "Token");
    public static Error InvitationAlreadyExists { get; } = Error.Conflict("auth.invitation_conflict", "An active invitation or staff account already exists for this email.", "Email");
    public static Error Concurrency { get; } = Error.Conflict("auth.concurrency", "The record changed concurrently. Reload and try again.");
}
