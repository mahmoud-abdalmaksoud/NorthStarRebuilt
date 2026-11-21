namespace NorthStar.Api.Common;

public static class AuthPolicies
{
    public const string Admin = "AdminOnly";
    public const string SubjectClaim = "sub";
    public const string CredentialRateLimit = "CredentialRequests";
    public const string OAuthClient = "OAuthClient";
}
