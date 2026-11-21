using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NorthStar.Application.Auth.Abstractions;

namespace NorthStar.Infrastructure.Auth.Tokens;

internal sealed class JwtAccessTokenIssuer(IOptions<JwtOptions> options, TimeProvider timeProvider) : IAccessTokenIssuer
{
    private readonly JwtOptions _options = options.Value;
    private readonly SigningCredentials _credentials = new(options.Value.CreateSigningKey(), JwtOptions.SigningAlgorithm);
    private readonly JsonWebTokenHandler _handler = new();

    public IssuedAccessToken Issue(string userId, string email, IReadOnlyCollection<string> roles)
    {
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var expiresAt = issuedAt.AddMinutes(_options.AccessTokenExpirationMinutes);
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _options.Issuer,
            Audience = _options.Audience,
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = userId,
                [JwtRegisteredClaimNames.Email] = email,
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
                [JwtOptions.RoleClaim] = roles.ToArray()
            }
        });

        return new IssuedAccessToken(token, expiresAt);
    }
}
