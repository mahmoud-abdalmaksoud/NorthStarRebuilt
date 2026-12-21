using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NorthStar.Application.Auth.Staff;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth.Staff;

internal sealed class StaffJwtAccessTokenIssuer(
    IOptions<StaffJwtOptions> staffOptions,
    IOptions<JwtOptions> jwtOptions,
    TimeProvider timeProvider) : IStaffAccessTokenIssuer
{
    private readonly StaffJwtOptions _staffOptions = staffOptions.Value;
    private readonly JwtOptions _jwtOptions = jwtOptions.Value;
    private readonly SigningCredentials _credentials = new(
        staffOptions.Value.ResolveSigningKey(jwtOptions.Value),
        JwtOptions.SigningAlgorithm);
    private readonly JsonWebTokenHandler _handler = new();

    public (string Token, DateTimeOffset ExpiresAtUtc) Issue(
        string userId,
        string email,
        string displayName,
        Guid sessionId,
        int permissionVersion,
        DateTimeOffset mfaVerifiedAtUtc,
        IReadOnlyCollection<string> roles)
    {
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(timeProvider.GetUtcNow().ToUnixTimeSeconds());
        var expiresAt = issuedAt.AddMinutes(_staffOptions.AccessTokenExpirationMinutes);

        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Sub] = userId,
            [JwtRegisteredClaimNames.Email] = email,
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
            ["token_use"] = "staff",
            ["sid"] = sessionId.ToString("D"),
            ["pver"] = permissionVersion,
            ["amr"] = "mfa",
            ["staff_name"] = displayName,
            ["mfa_verified_at"] = mfaVerifiedAtUtc.ToUnixTimeSeconds(),
            ["staff_role"] = roles.ToArray()
        };

        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = _staffOptions.ResolveIssuer(_jwtOptions),
            Audience = _staffOptions.Audience,
            IssuedAt = issuedAt.UtcDateTime,
            NotBefore = issuedAt.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
            Claims = claims
        });

        return (token, expiresAt);
    }
}
