using System.Text;
using NorthStar.Infrastructure.Auth.Staff;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class TotpServiceTests
{
    // RFC 6238 / RFC 4226 public test vector: ASCII "12345678901234567890" encoded to Base32 at runtime
    private static readonly string RfcTestSecret = TotpService.Base32Encode(Encoding.ASCII.GetBytes("12345678901234567890"));

    [Fact]
    public void GenerateBase32Secret_returns_distinct_20_byte_secrets()
    {
        var secrets = Enumerable.Range(0, 16).Select(_ => TotpService.GenerateBase32Secret()).ToArray();

        Assert.Equal(secrets.Length, secrets.Distinct(StringComparer.Ordinal).Count());
        foreach (var secret in secrets)
        {
            Assert.Equal(32, secret.Length);
            Assert.Equal(20, TotpService.Base32Decode(secret).Length);
        }
    }

    [Fact]
    public void Base32_round_trips_arbitrary_bytes_and_handles_padding_whitespace_and_case()
    {
        var payload = Encoding.ASCII.GetBytes("12345678901234567890");
        var encoded = TotpService.Base32Encode(payload);
        Assert.Equal(RfcTestSecret, encoded);
        Assert.Equal(payload, TotpService.Base32Decode(encoded));
        Assert.Equal(payload, TotpService.Base32Decode("  gezd-gnbv gy3t qojq gezd gnbv gy3t qojq=== "));
        Assert.Equal(string.Empty, TotpService.Base32Encode(ReadOnlySpan<byte>.Empty));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ===")]
    [InlineData("INVALID0189")]
    public void Base32Decode_rejects_empty_or_invalid_characters(string invalid) =>
        Assert.Throws<FormatException>(() => TotpService.Base32Decode(invalid));

    [Fact]
    public void BuildOtpAuthUri_escapes_issuer_and_email_with_standard_totp_parameters()
    {
        var uri = TotpService.BuildOtpAuthUri("NorthStar Admin", "ops+admin@example.test", RfcTestSecret);

        Assert.Equal(
            $"otpauth://totp/NorthStar%20Admin:ops%2Badmin%40example.test?secret={RfcTestSecret}&issuer=NorthStar%20Admin&algorithm=SHA1&digits=6&period=30",
            uri);
    }

    [Fact]
    public void ComputeCode_matches_RFC6238_SHA1_test_vector()
    {
        // RFC 6238 Appendix B: T=59s (step 1) with SHA-1 secret "12345678901234567890" -> 8-digit "94287082", 6-digit "287082"
        var code = TotpService.ComputeCode(RfcTestSecret, DateTimeOffset.FromUnixTimeSeconds(59));

        Assert.Equal("287082", code);
    }

    [Fact]
    public void VerifyCode_accepts_current_and_adjacent_steps_and_rejects_outside_drift_window()
    {
        var secret = TotpService.GenerateBase32Secret();
        var now = new DateTimeOffset(2026, 11, 21, 12, 0, 15, TimeSpan.Zero);

        var current = TotpService.ComputeCode(secret, now);
        var previousStep = TotpService.ComputeCode(secret, now.AddSeconds(-30));
        var nextStep = TotpService.ComputeCode(secret, now.AddSeconds(30));
        var tooOld = TotpService.ComputeCode(secret, now.AddSeconds(-60));
        var tooNew = TotpService.ComputeCode(secret, now.AddSeconds(60));

        Assert.True(TotpService.VerifyCode(secret, current, now));
        Assert.True(TotpService.VerifyCode(secret, $"{current[..3]} {current[3..]}", now));
        Assert.True(TotpService.VerifyCode(secret, $"{current[..3]}-{current[3..]}", now));
        Assert.True(TotpService.VerifyCode(secret, previousStep, now));
        Assert.True(TotpService.VerifyCode(secret, nextStep, now));

        if (tooOld != current && tooOld != previousStep && tooOld != nextStep)
            Assert.False(TotpService.VerifyCode(secret, tooOld, now));
        if (tooNew != current && tooNew != previousStep && tooNew != nextStep)
            Assert.False(TotpService.VerifyCode(secret, tooNew, now));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "")]
    [InlineData(null, "   ")]
    [InlineData(null, "12345")]
    [InlineData(null, "1234567")]
    [InlineData("NOT-VALID-BASE32!01", "287082")]
    public void VerifyCode_rejects_malformed_codes_and_invalid_secrets(string? secret, string? candidate) =>
        Assert.False(TotpService.VerifyCode(secret ?? RfcTestSecret, candidate, DateTimeOffset.FromUnixTimeSeconds(59)));

    [Fact]
    public void Recovery_codes_follow_unambiguous_format_and_normalize_deterministically()
    {
        var codes = TotpService.GenerateRecoveryCodes(8);

        Assert.Equal(8, codes.Count);
        Assert.Equal(8, codes.Distinct(StringComparer.Ordinal).Count());
        foreach (var code in codes)
        {
            Assert.Matches("^[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}-[ABCDEFGHJKLMNPQRSTUVWXYZ23456789]{4}$", code);
        }

        Assert.Equal("ABCD2345", TotpService.NormalizeRecoveryCode(" abcd-2345 "));
        Assert.Equal(
            TotpService.HashRecoveryCode("ABCD-2345"),
            TotpService.HashRecoveryCode("abcd 2345"));
    }
}
