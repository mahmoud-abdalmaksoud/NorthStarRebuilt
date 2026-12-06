using MediatR;

namespace NorthStar.Application.Auth.Abstractions;

public interface IAuthAccounts
{
    Task<Result<AuthUser>> RegisterAsync(string email, string password, CancellationToken cancellationToken);
    Task<AuthenticatedAccount?> AuthenticateAsync(string email, string password, CancellationToken cancellationToken);
    Task<Result<AuthenticatedAccount>> AuthenticateExternalAsync(string provider, ExternalIdentity identity, CancellationToken cancellationToken);
    Task<AuthUser?> FindAsync(string userId, CancellationToken cancellationToken, string? requiredSecurityStamp = null);
    Task<Result<Unit>> ChangePasswordAsync(string userId, string currentPassword, string newPassword, CancellationToken cancellationToken);
    Task<PasswordResetMessage?> CreatePasswordResetAsync(string email, CancellationToken cancellationToken);
    Task<Result<Unit>> ResetPasswordAsync(string email, string code, string newPassword, CancellationToken cancellationToken);
    Task<Result<Unit>> AssignRoleAsync(string userId, string role, CancellationToken cancellationToken);
    Task<Result<Unit>> RevokeAllSessionsAsync(string userId, CancellationToken cancellationToken) =>
        Task.FromResult(Result<Unit>.Success(Unit.Value));
}

public sealed class AuthenticatedAccount(AuthUser user, string? securityStamp)
{
    public AuthUser User { get; } = user;
    public string? SecurityStamp { get; } = securityStamp;
}
