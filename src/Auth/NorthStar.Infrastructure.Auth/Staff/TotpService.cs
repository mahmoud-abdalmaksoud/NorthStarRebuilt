using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace NorthStar.Infrastructure.Auth.Staff;

internal static class TotpService
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int TimeStepSeconds = 30;
    private const int Digits = 6;
    private const int AllowedDriftSteps = 1;

    internal static string GenerateBase32Secret(int byteLength = 20)
    {
        Span<byte> buffer = stackalloc byte[byteLength];
        RandomNumberGenerator.Fill(buffer);
        return Base32Encode(buffer);
    }

    internal static string BuildOtpAuthUri(string issuer, string email, string base32Secret)
    {
        var encodedIssuer = Uri.EscapeDataString(issuer);
        var encodedAccount = Uri.EscapeDataString(email);
        return $"otpauth://totp/{encodedIssuer}:{encodedAccount}?secret={base32Secret}&issuer={encodedIssuer}&algorithm=SHA1&digits={Digits}&period={TimeStepSeconds}";
    }

    internal static string ComputeCode(string base32Secret, DateTimeOffset utcNow)
    {
        var key = Base32Decode(base32Secret);
        var counter = utcNow.ToUnixTimeSeconds() / TimeStepSeconds;
        return ComputeHotp(key, counter);
    }

    internal static bool VerifyCode(string base32Secret, string? candidateCode, DateTimeOffset utcNow)
    {
        if (string.IsNullOrWhiteSpace(candidateCode))
            return false;

        var normalized = NormalizeDigits(candidateCode);
        if (normalized.Length != Digits)
            return false;

        byte[] key;
        try
        {
            key = Base32Decode(base32Secret);
        }
        catch (FormatException)
        {
            return false;
        }

        var currentStep = utcNow.ToUnixTimeSeconds() / TimeStepSeconds;
        var candidateBytes = Encoding.ASCII.GetBytes(normalized);
        var matched = false;

        for (var offset = -AllowedDriftSteps; offset <= AllowedDriftSteps; offset++)
        {
            var expected = ComputeHotp(key, currentStep + offset);
            var expectedBytes = Encoding.ASCII.GetBytes(expected);
            if (CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes))
            {
                matched = true;
            }
        }

        return matched;
    }

    internal static IReadOnlyList<string> GenerateRecoveryCodes(int count = 8)
    {
        var codes = new string[count];
        Span<byte> randomBytes = stackalloc byte[8];
        Span<char> chars = stackalloc char[9];

        for (var i = 0; i < count; i++)
        {
            RandomNumberGenerator.Fill(randomBytes);
            for (var c = 0; c < 4; c++)
                chars[c] = RecoveryAlphabet[randomBytes[c] % RecoveryAlphabet.Length];
            chars[4] = '-';
            for (var c = 0; c < 4; c++)
                chars[5 + c] = RecoveryAlphabet[randomBytes[4 + c] % RecoveryAlphabet.Length];
            codes[i] = new string(chars);
        }

        return codes;
    }

    internal static byte[] HashRecoveryCode(string code)
    {
        var normalized = NormalizeRecoveryCode(code);
        return SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
    }

    internal static string NormalizeRecoveryCode(string code) =>
        new(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    private static string NormalizeDigits(string code) =>
        new(code.Where(char.IsAsciiDigit).ToArray());

    [SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 4226/6238 TOTP requires HMAC-SHA1 for authenticator app interoperability; HMAC-SHA1 is not affected by SHA-1 collision attacks.")]
    private static string ComputeHotp(byte[] key, long counter)
    {
        Span<byte> counterBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counterBytes, counter);

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(key, counterBytes, hash);

        var offset = hash[^1] & 0x0F;
        var binaryCode =
            ((hash[offset] & 0x7F) << 24) |
            (hash[offset + 1] << 16) |
            (hash[offset + 2] << 8) |
            hash[offset + 3];

        var otp = binaryCode % 1_000_000;
        return otp.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static string Base32Encode(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return string.Empty;
        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                output.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 0x1F]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            output.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);
        }

        return output.ToString();
    }

    internal static byte[] Base32Decode(string base32)
    {
        var cleaned = base32.Trim().TrimEnd('=').ToUpperInvariant();
        if (cleaned.Length == 0)
            throw new FormatException("Base32 string cannot be empty.");

        var bytes = new List<byte>(cleaned.Length * 5 / 8);
        int buffer = 0, bitsLeft = 0;

        foreach (var ch in cleaned)
        {
            if (char.IsWhiteSpace(ch) || ch == '-') continue;
            var val = Base32Alphabet.IndexOf(ch);
            if (val < 0)
                throw new FormatException($"Invalid Base32 character '{ch}'.");

            buffer = (buffer << 5) | val;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bytes.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return bytes.ToArray();
    }
}
