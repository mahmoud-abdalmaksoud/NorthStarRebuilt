using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using NorthStar.Infrastructure.Auth.Staff;
using NorthStar.Infrastructure.Auth.Tokens;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class StaffJwtAndOptionsTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void JwtOptions_validates_current_and_previous_signing_keys()
    {
        var validKey = NewKeyBase64(32);
        var shortKey = NewKeyBase64(16);

        Assert.True(new JwtOptions { SecretKey = validKey }.HasValidSigningKey());
        Assert.False(new JwtOptions { SecretKey = "" }.HasValidSigningKey());
        Assert.False(new JwtOptions { SecretKey = shortKey }.HasValidSigningKey());
        Assert.False(new JwtOptions { SecretKey = "not-base64!!!" }.HasValidSigningKey());

        Assert.True(new JwtOptions { PreviousSecretKey = null }.HasValidPreviousSigningKey());
        Assert.True(new JwtOptions { PreviousSecretKey = validKey }.HasValidPreviousSigningKey());
        Assert.False(new JwtOptions { PreviousSecretKey = shortKey }.HasValidPreviousSigningKey());
        Assert.False(new JwtOptions { PreviousSecretKey = "bad-base64!" }.HasValidPreviousSigningKey());
    }

    [Fact]
    public async Task StaffJwtAccessTokenIssuer_issues_expected_claims_and_validates_with_combined_parameters()
    {
        var customerKey = NewKeyBase64(32);
        var staffKey = NewKeyBase64(32);
        var staffPrevKey = NewKeyBase64(32);
        var customerOptions = new JwtOptions
        {
            Issuer = "NorthStar.Api",
            Audience = "NorthStar.Web",
            SecretKey = customerKey,
            AccessTokenExpirationMinutes = 15
        };
        var staffOptions = new StaffJwtOptions
        {
            Issuer = "NorthStar.AdminApi",
            Audience = "NorthStar.Admin",
            SecretKey = staffKey,
            PreviousSecretKey = staffPrevKey,
            AccessTokenExpirationMinutes = 10
        };

        var sessionId = Guid.NewGuid();
        var mfaVerifiedAt = Now.AddMinutes(-2);
        var issuer = new StaffJwtAccessTokenIssuer(
            Options.Create(staffOptions),
            Options.Create(customerOptions),
            new FixedTimeProvider(Now));

        var (token, expiresAt) = issuer.Issue(
            userId: "staff-1",
            email: "admin@northstar.test",
            displayName: "Ops Admin",
            sessionId: sessionId,
            permissionVersion: 4,
            mfaVerifiedAtUtc: mfaVerifiedAt,
            roles: ["SuperAdmin", "Support"]);

        Assert.Equal(Now.AddMinutes(10), expiresAt);

        var jwt = new JsonWebToken(token);
        Assert.Equal("HS256", jwt.Alg);
        Assert.Equal("staff-1", jwt.Subject);
        Assert.Equal("admin@northstar.test", jwt.GetClaim(JwtRegisteredClaimNames.Email).Value);
        Assert.Equal("staff", jwt.GetClaim("token_use").Value);
        Assert.Equal(sessionId.ToString("D"), jwt.GetClaim("sid").Value);
        Assert.Equal("4", jwt.GetClaim("pver").Value);
        Assert.Equal("mfa", jwt.GetClaim("amr").Value);
        Assert.Equal("Ops Admin", jwt.GetClaim("staff_name").Value);
        Assert.Equal(mfaVerifiedAt.ToUnixTimeSeconds().ToString(), jwt.GetClaim("mfa_verified_at").Value);
        Assert.Equal(["SuperAdmin", "Support"], jwt.Claims.Where(c => c.Type == "staff_role").Select(c => c.Value));
        Assert.Equal("NorthStar.AdminApi", jwt.Issuer);
        Assert.Equal("NorthStar.Admin", Assert.Single(jwt.Audiences));

        var validationParams = staffOptions.CreateCombinedValidationParameters(customerOptions);
        validationParams.LifetimeValidator = (_, _, _, _) => true; // deterministic without wall-clock coupling
        var handler = new JsonWebTokenHandler();

        var staffValidation = await handler.ValidateTokenAsync(token, validationParams);
        Assert.True(staffValidation.IsValid);

        // Also validates a customer JWT using the same combined validation parameters
        var customerIssuer = new JwtAccessTokenIssuer(Options.Create(customerOptions), new FixedTimeProvider(Now));
        var customerToken = customerIssuer.Issue("cust-1", "cust@northstar.test", ["Customer"]);
        var customerValidation = await handler.ValidateTokenAsync(customerToken.Token, validationParams);
        Assert.True(customerValidation.IsValid);

        // Rejects a token signed with an unknown key
        var rogueIssuer = new StaffJwtAccessTokenIssuer(
            Options.Create(new StaffJwtOptions { SecretKey = NewKeyBase64(32), Issuer = "NorthStar.AdminApi" }),
            Options.Create(customerOptions),
            new FixedTimeProvider(Now));
        var (rogueToken, _) = rogueIssuer.Issue("staff-1", "admin@northstar.test", "Rogue", sessionId, 1, Now, ["SuperAdmin"]);
        var rogueValidation = await handler.ValidateTokenAsync(rogueToken, validationParams);
        Assert.False(rogueValidation.IsValid);
    }

    [Fact]
    public async Task StaffJwtOptions_falls_back_to_customer_issuer_and_keys_when_omitted_and_supports_key_rotation()
    {
        var customerCurrent = NewKeyBase64(32);
        var customerPrevious = NewKeyBase64(32);
        var customerOptions = new JwtOptions
        {
            Issuer = "NorthStar.Api",
            Audience = "NorthStar.Web",
            SecretKey = customerCurrent,
            PreviousSecretKey = customerPrevious
        };
        var staffOptions = new StaffJwtOptions(); // Issuer & SecretKey omitted -> fallback to customer

        Assert.Equal("NorthStar.Api", staffOptions.ResolveIssuer(customerOptions));
        Assert.True(staffOptions.HasValidOptionalKeys());
        Assert.Equal(2, staffOptions.ResolveValidationKeys(customerOptions).Count());

        // Issue a token signed with the previous customer key and ensure combined validation still accepts it
        var oldCustomerOptions = new JwtOptions
        {
            Issuer = "NorthStar.Api",
            Audience = "NorthStar.Web",
            SecretKey = customerPrevious
        };
        var oldIssuer = new StaffJwtAccessTokenIssuer(
            Options.Create(staffOptions),
            Options.Create(oldCustomerOptions),
            new FixedTimeProvider(Now));
        var (rotatedToken, _) = oldIssuer.Issue("staff-2", "rot@northstar.test", "Rot", Guid.NewGuid(), 1, Now, ["Support"]);

        var validationParams = staffOptions.CreateCombinedValidationParameters(customerOptions);
        validationParams.LifetimeValidator = (_, _, _, _) => true;
        var result = await new JsonWebTokenHandler().ValidateTokenAsync(rotatedToken, validationParams);
        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("short", null, false)]
    [InlineData(null, "not-base64!", false)]
    [InlineData("", "", true)]
    public void StaffJwtOptions_HasValidOptionalKeys_rejects_short_or_malformed_keys(string? key, string? prevKey, bool expected)
    {
        var options = new StaffJwtOptions { SecretKey = key, PreviousSecretKey = prevKey };
        Assert.Equal(expected, options.HasValidOptionalKeys());
    }

    private static string NewKeyBase64(int bytes) => Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
