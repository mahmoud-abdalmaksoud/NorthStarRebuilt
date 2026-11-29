using System.Text.RegularExpressions;

namespace NorthStarRebuilt.Logging.Security;

public static partial class SensitiveDataMasker
{
    public const string RedactedValue = "[REDACTED]";

    private static readonly string[] SensitiveKeyFragments =
    [
        "password",
        "passwd",
        "passphrase",
        "accesstoken",
        "refreshtoken",
        "idtoken",
        "bearertoken",
        "resettoken",
        "verificationtoken",
        "authtoken",
        "securitytoken",
        "paymenttoken",
        "authorization",
        "apikey",
        "clientsecret",
        "webhooksecret",
        "signingkey",
        "privatekey",
        "secretkey",
        "connectionstring",
        "creditcard",
        "cardnumber",
        "securitycode",
        "cardexpiry",
        "expirydate",
        "expirationdate",
        "bankaccount",
        "routingnumber",
        "paymentcredential",
        "paymentpayload",
        "socialsecurity",
        "nationalid",
        "dateofbirth"
    ];

    private static readonly HashSet<string> ExactSensitiveKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "pwd",
        "token",
        "jwt",
        "bearer",
        "secret",
        "cookie",
        "setcookie",
        "pan",
        "cardpan",
        "cvv",
        "cvc",
        "csc",
        "cardcvv",
        "cardcvc",
        "iban",
        "ssn",
        "taxid",
        "dob",
        "pin",
        "authcode",
        "oauthcode",
        "signature",
        "xsignature",
        "xwebhooksignature",
        "xapikey"
    };

    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;

        var compact = key.Trim()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        if (ExactSensitiveKeys.Contains(compact)) return true;

        foreach (var fragment in SensitiveKeyFragments)
        {
            if (compact.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public static string? ScrubText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        var result = BearerTokenRegex().Replace(value, "Bearer " + RedactedValue);
        result = JwtRegex().Replace(result, RedactedValue);
        result = KeyValueSecretRegex().Replace(result, match => match.Groups[1].Value + RedactedValue);
        result = CreditCardRegex().Replace(result, match =>
        {
            var digits = ExtractDigits(match.Value);
            return digits.Length is >= 13 and <= 19 && PassesLuhn(digits)
                ? RedactedValue
                : match.Value;
        });

        return result;
    }

    public static string MaskEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return RedactedValue;

        var trimmed = email.Trim();
        var atIndex = trimmed.IndexOf('@');
        if (atIndex <= 0 || atIndex == trimmed.Length - 1) return RedactedValue;

        var local = trimmed[..atIndex];
        var domain = trimmed[(atIndex + 1)..];
        var visiblePrefix = local.Length == 1 ? "*" : local[0] + "***";
        return $"{visiblePrefix}@{domain}";
    }

    private static string ExtractDigits(string input)
    {
        Span<char> buffer = stackalloc char[input.Length];
        var count = 0;
        foreach (var ch in input)
        {
            if (char.IsAsciiDigit(ch))
                buffer[count++] = ch;
        }
        return new string(buffer[..count]);
    }

    private static bool PassesLuhn(string digits)
    {
        var sum = 0;
        var alternate = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var n = digits[i] - '0';
            if (alternate)
            {
                n *= 2;
                if (n > 9) n -= 9;
            }
            sum += n;
            alternate = !alternate;
        }
        return sum % 10 == 0;
    }

    [GeneratedRegex(@"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"(?i)((?:password|passwd|pwd|secret|token|apikey|api_key|authorization|cvv|cvc)\s*[:=]\s*)([^;,\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){13,19}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CreditCardRegex();
}
