namespace NorthStar.Application.Auth;

public static class AuthErrors
{
    public static Error InvalidCredentials { get; } = new("auth.invalid_credentials", "The email or password is incorrect.", ErrorKind.Unauthorized);
    public static Error InvalidOAuthCredentials { get; } = new("auth.invalid_oauth_credentials", "The provider sign-in could not be verified.", ErrorKind.Unauthorized);
    public static Error OAuthUnavailable { get; } = new("auth.oauth_unavailable", "The requested sign-in provider is unavailable.", ErrorKind.Unavailable);
    public static Error OAuthRequestForbidden { get; } = new("auth.oauth_request_forbidden", "This client cannot submit provider sign-in requests.", ErrorKind.Forbidden);
    public static Error InvalidSession { get; } = new("auth.invalid_session", "The refresh token is invalid or expired.", ErrorKind.Unauthorized);
    public static Error EmailConflict { get; } = Error.Conflict("auth.email_conflict", "An account already uses this email address.", "Email");
    public static Error UserNotFound { get; } = new("auth.user_not_found", "User was not found.", ErrorKind.NotFound);
    public static Error RoleNotFound { get; } = new("auth.role_not_found", "Role was not found.", ErrorKind.NotFound);
    public static Error Forbidden { get; } = new("auth.forbidden", "You do not have access to this operation.", ErrorKind.Forbidden);
    public static Error InvalidEmail { get; } = new("auth.invalid_email", "Enter a valid email address.", ErrorKind.Validation, "Email");
    public static Error InvalidPassword { get; } = new("auth.invalid_password",
        "Use at least 12 characters with uppercase and lowercase letters, a digit, and a symbol.", ErrorKind.Validation);
    public static Error InvalidCurrentPassword { get; } = new("auth.invalid_current_password", "The current password is incorrect.",
        ErrorKind.Validation, "CurrentPassword");
    public static Error InvalidResetCode { get; } = new("auth.invalid_reset_code", "The password reset code is invalid or expired.",
        ErrorKind.Validation, "Code");
    public static Error PasswordResetUnavailable { get; } = new("auth.password_reset_unavailable", "Password reset email is unavailable.", ErrorKind.Unavailable);
    public static Error RegistrationUnavailable { get; } = new("auth.registration_unavailable", "Registration is unavailable.", ErrorKind.Unavailable);
    public static Error Concurrency { get; } = Error.Conflict("auth.concurrency", "The account changed. Retry the operation.");
}
