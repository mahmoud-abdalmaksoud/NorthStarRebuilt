using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth.Staff;

public sealed class StaffJwtOptions
{
    public const string SectionName = "StaffJwt";

    public string? Issuer { get; init; }
    public string Audience { get; init; } = "NorthStar.Admin";
    public string? SecretKey { get; init; }
    public string? PreviousSecretKey { get; init; }
    public int AccessTokenExpirationMinutes { get; init; } = 10;
    public int IdleTimeoutMinutes { get; init; } = 30;
    public int AbsoluteTimeoutHours { get; init; } = 8;
    public int FreshMfaWindowMinutes { get; init; } = 5;
    public int ChallengeExpirationMinutes { get; init; } = 10;
    public int InvitationExpirationHours { get; init; } = 48;
    public bool RequireMfa { get; init; } = true;

    internal string ResolveIssuer(JwtOptions fallback) =>
        !string.IsNullOrWhiteSpace(Issuer) ? Issuer.Trim() : fallback.Issuer;

    internal SymmetricSecurityKey ResolveSigningKey(JwtOptions fallback)
    {
        var raw = !string.IsNullOrWhiteSpace(SecretKey) ? SecretKey : fallback.SecretKey;
        return new SymmetricSecurityKey(Convert.FromBase64String(raw));
    }

    internal IEnumerable<SecurityKey> ResolveValidationKeys(JwtOptions fallback)
    {
        var keys = new List<SecurityKey> { ResolveSigningKey(fallback) };
        if (!string.IsNullOrWhiteSpace(PreviousSecretKey))
            keys.Add(new SymmetricSecurityKey(Convert.FromBase64String(PreviousSecretKey)));
        if (string.IsNullOrWhiteSpace(SecretKey) && !string.IsNullOrWhiteSpace(fallback.PreviousSecretKey))
            keys.Add(new SymmetricSecurityKey(Convert.FromBase64String(fallback.PreviousSecretKey)));
        return keys;
    }

    internal bool HasValidOptionalKeys() =>
        IsOptionalBase64KeyValid(SecretKey) && IsOptionalBase64KeyValid(PreviousSecretKey);

    private static bool IsOptionalBase64KeyValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        try { return Convert.FromBase64String(value).Length >= 32; }
        catch (FormatException) { return false; }
    }

    public TokenValidationParameters CreateCombinedValidationParameters(JwtOptions customerJwt)
    {
        var baseParams = customerJwt.CreateValidationParameters();
        var keys = new List<SecurityKey>(baseParams.IssuerSigningKeys ?? []);
        foreach (var staffKey in ResolveValidationKeys(customerJwt))
            keys.Add(staffKey);

        var issuers = new HashSet<string>(StringComparer.Ordinal) { customerJwt.Issuer, ResolveIssuer(customerJwt) };
        var audiences = new HashSet<string>(StringComparer.Ordinal) { customerJwt.Audience, Audience };

        baseParams.ValidIssuer = null;
        baseParams.ValidIssuers = issuers;
        baseParams.ValidAudience = null;
        baseParams.ValidAudiences = audiences;
        baseParams.IssuerSigningKeys = keys;
        baseParams.NameClaimType = JwtRegisteredClaimNames.Sub;
        return baseParams;
    }
}
