namespace NorthStar.Api.Auth.Contracts;

public sealed class CredentialsRequest
{
    public required string Email { get; init; }
    public required string Password { get; init; }
}

public sealed class OAuthLoginRequest
{
    public required string Code { get; init; }
}

public sealed class RefreshTokenRequest
{
    public required string RefreshToken { get; init; }
}

public sealed class ChangePasswordRequest
{
    public required string CurrentPassword { get; init; }
    public required string NewPassword { get; init; }
}

public sealed class ForgotPasswordRequest
{
    public required string Email { get; init; }
}

public sealed class ResetPasswordRequest
{
    public required string Email { get; init; }
    public required string Code { get; init; }
    public required string NewPassword { get; init; }
}

public sealed class AssignRoleRequest
{
    public required string Role { get; init; }
}
