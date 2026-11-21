using MediatR;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Application.Auth;

public sealed record AuthUser(string Id, string Email, IReadOnlyList<string> Roles);

public sealed class AuthSession(IssuedAccessToken access, IssuedRefreshToken refresh)
{
    public string AccessToken => access.Token;
    public DateTimeOffset AccessTokenExpiresAt => access.ExpiresAt;
    public string RefreshToken => refresh.Token;
    public DateTimeOffset RefreshTokenExpiresAt => refresh.ExpiresAt;

    internal static async Task<AuthSession?> IssueAsync(AuthenticatedAccount account, IAccessTokenIssuer accessTokens,
        IRefreshTokenService refreshTokens, CancellationToken cancellationToken)
    {
        var user = account.User;
        var refresh = await refreshTokens.IssueAsync(user.Id, account.SecurityStamp, cancellationToken);
        return refresh is null ? null : new AuthSession(accessTokens.Issue(user.Id, user.Email, user.Roles), refresh);
    }
}

public interface IAuthRequest<T> : IRequest<Result<T>>, IValidatedRequest
{
    string IValidatedRequest.ValidationErrorCode => "auth.validation";
}
