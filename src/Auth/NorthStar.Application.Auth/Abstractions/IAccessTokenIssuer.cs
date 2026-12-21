namespace NorthStar.Application.Auth.Abstractions;

public interface IAccessTokenIssuer
{
    IssuedAccessToken Issue(string userId, string email, IReadOnlyCollection<string> roles);
}

public sealed record IssuedAccessToken(string Token, DateTimeOffset ExpiresAt);
