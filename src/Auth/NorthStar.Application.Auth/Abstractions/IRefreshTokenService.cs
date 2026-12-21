namespace NorthStar.Application.Auth.Abstractions;

public interface IRefreshTokenService
{
    Task<IssuedRefreshToken?> IssueAsync(string userId, string? securityStamp, CancellationToken cancellationToken);
    Task<RotatedRefreshToken?> RotateAsync(string? refreshToken, CancellationToken cancellationToken);
    Task RevokeAsync(string userId, string? refreshToken, CancellationToken cancellationToken);
    Task RevokeAllForUserAsync(string userId, CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed class IssuedRefreshToken(string token, DateTimeOffset expiresAt)
{
    public string Token { get; } = token;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
}

public sealed class RotatedRefreshToken(string userId, string securityStamp, IssuedRefreshToken refreshToken)
{
    public string UserId { get; } = userId;
    public string SecurityStamp { get; } = securityStamp;
    public IssuedRefreshToken RefreshToken { get; } = refreshToken;
}
