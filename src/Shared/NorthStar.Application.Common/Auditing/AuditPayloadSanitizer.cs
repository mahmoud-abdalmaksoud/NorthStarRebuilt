using System.Text.Json;
using System.Text.RegularExpressions;

namespace NorthStar.Application.Common.Auditing;

public static partial class AuditPayloadSanitizer
{
    private const int MaxJsonLength = 8000;
    private const int MaxStringLength = 500;

    private static readonly string[] SensitiveKeyFragments =
    [
        "password",
        "secret",
        "token",
        "totp",
        "recovery",
        "credential",
        "apikey",
        "api_key",
        "authorization",
        "cookie",
        "card",
        "cvv",
        "cvc",
        "pan",
        "iban",
        "ssn",
        "phone",
        "street",
        "address",
        "postal",
        "zip"
    ];

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    public static string? SanitizeToJson(IReadOnlyDictionary<string, object?>? values)
    {
        if (values is null || values.Count == 0)
            return null;

        var sanitized = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in values)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            var normalizedKey = key.Trim();
            if (IsEmailKey(normalizedKey))
            {
                sanitized[normalizedKey] = value is string email ? LogDataMasker.MaskEmail(email) : LogDataMasker.RedactedValue;
                continue;
            }

            if (IsSensitiveKey(normalizedKey))
            {
                sanitized[normalizedKey] = LogDataMasker.RedactedValue;
                continue;
            }

            sanitized[normalizedKey] = SanitizeValue(value, depth: 0);
        }

        var json = JsonSerializer.Serialize(sanitized, SerializerOptions);
        return json.Length > MaxJsonLength ? json[..MaxJsonLength] : json;
    }

    public static string? SanitizeText(string? text, int maxLength = MaxStringLength)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var cleaned = ScrubInlineSecrets(text.Trim());
        return cleaned.Length > maxLength ? cleaned[..maxLength] : cleaned;
    }

    private static object? SanitizeValue(object? value, int depth)
    {
        if (value is null || depth > 3)
            return value is null ? null : LogDataMasker.RedactedValue;

        return value switch
        {
            string s => SanitizeText(s),
            bool or byte or short or int or long or float or double or decimal or Guid or DateTime or DateTimeOffset => value,
            Enum e => e.ToString(),
            IReadOnlyDictionary<string, object?> nested => nested.ToDictionary(
                pair => pair.Key,
                pair => IsEmailKey(pair.Key)
                    ? (pair.Value is string email ? LogDataMasker.MaskEmail(email) : LogDataMasker.RedactedValue)
                    : IsSensitiveKey(pair.Key)
                        ? LogDataMasker.RedactedValue
                        : SanitizeValue(pair.Value, depth + 1),
                StringComparer.Ordinal),
            IEnumerable<string> stringList => stringList.Take(50).Select(item => SanitizeText(item)).ToArray(),
            _ => SanitizeText(value.ToString())
        };
    }

    private static bool IsEmailKey(string key) =>
        key.Contains("email", StringComparison.OrdinalIgnoreCase);

    private static bool IsSensitiveKey(string key) =>
        SensitiveKeyFragments.Any(fragment => key.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static string ScrubInlineSecrets(string input)
    {
        var scrubbed = BearerRegex().Replace(input, "Bearer [REDACTED]");
        scrubbed = JwtRegex().Replace(scrubbed, "[REDACTED]");
        scrubbed = StripeKeyRegex().Replace(scrubbed, "[REDACTED]");
        return scrubbed;
    }

    [GeneratedRegex(@"Bearer\s+[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b(?:sk|rk|whsec)_(?:live|test)_[A-Za-z0-9]{10,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex StripeKeyRegex();
}
