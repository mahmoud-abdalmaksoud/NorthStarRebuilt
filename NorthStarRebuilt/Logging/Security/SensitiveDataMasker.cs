using System.Text.RegularExpressions;
using NorthStar.Application.Common;

namespace NorthStarRebuilt.Logging.Security;

public static partial class SensitiveDataMasker
{
    public const string RedactedValue = LogDataMasker.RedactedValue;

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
        "stripesignature",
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
        result = StripeSecretRegex().Replace(result, RedactedValue);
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

    public static string MaskEmail(string? email) => LogDataMasker.MaskEmail(email);

    /// <summary>
    /// Returns the original exception unchanged when no secret patterns appear in its serialized form;
    /// otherwise returns a sanitized wrapper preserving the original type name, scrubbed message,
    /// scrubbed stack trace, and recursively sanitized inner exception.
    /// </summary>
    public static Exception SanitizeException(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var originalText = exception.ToString();
        var scrubbedText = ScrubText(originalText);
        if (string.Equals(originalText, scrubbedText, StringComparison.Ordinal))
        {
            return exception;
        }

        return CreateSanitizedException(exception);
    }

    private static Exception CreateSanitizedException(Exception exception)
    {
        var scrubbedMessage = ScrubText(exception.Message) ?? string.Empty;
        var scrubbedStack = ScrubText(exception.StackTrace);
        var sanitizedInner = exception.InnerException is not null
            ? CreateSanitizedException(exception.InnerException)
            : null;

        return new SanitizedLogException(
            exception.GetType().FullName ?? exception.GetType().Name,
            scrubbedMessage,
            scrubbedStack,
            sanitizedInner);
    }

    private sealed class SanitizedLogException(
        string originalTypeName,
        string message,
        string? stackTrace,
        Exception? innerException)
        : Exception($"[{originalTypeName}] {message}", innerException)
    {
        public override string? StackTrace => stackTrace;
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

    [GeneratedRegex(@"(?i)((?:password|passwd|pwd|secret|client_secret|webhook_secret|access_token|refresh_token|id_token|token|apikey|api_key|x-api-key|authorization|signature|cvv|cvc)\s*[:=]\s*)(?:""[^""]*""|'[^']*'|[^;,&\s""']+)", RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSecretRegex();

    [GeneratedRegex(@"\b(?:sk|rk)_(?:test|live)_[A-Za-z0-9]{10,}\b|\bwhsec_[A-Za-z0-9]{10,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex StripeSecretRegex();

    [GeneratedRegex(@"(?<!\d)(?:\d[ -]?){13,19}(?!\d)", RegexOptions.CultureInvariant)]
    private static partial Regex CreditCardRegex();
}
