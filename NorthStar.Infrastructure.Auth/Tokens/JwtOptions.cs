using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace NorthStar.Infrastructure.Auth.Tokens;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";
    internal const string RoleClaim = "role";
    internal const string SigningAlgorithm = SecurityAlgorithms.HmacSha256;

    public string Issuer { get; init; } = string.Empty;
    public string Audience { get; init; } = string.Empty;
    public string SecretKey { get; init; } = string.Empty;
    public int AccessTokenExpirationMinutes { get; init; } = 15;

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        ValidateAudience = true,
        ValidAudience = Audience,
        IgnoreTrailingSlashWhenValidatingAudience = false,
        RequireAudience = true,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = CreateSigningKey(),
        RequireSignedTokens = true,
        ValidAlgorithms = [SigningAlgorithm],
        ValidateLifetime = true,
        RequireExpirationTime = true,
        ClockSkew = TimeSpan.FromSeconds(30),
        NameClaimType = JwtRegisteredClaimNames.Sub,
        RoleClaimType = RoleClaim
    };

    internal SymmetricSecurityKey CreateSigningKey() => new(Convert.FromBase64String(SecretKey));

    internal bool HasValidSigningKey()
    {
        if (string.IsNullOrWhiteSpace(SecretKey)) return false;

        try
        {
            return Convert.FromBase64String(SecretKey).Length >= 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
