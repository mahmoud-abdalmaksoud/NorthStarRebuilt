namespace NorthStar.Application.Common;

/// <summary>
/// Framework-independent PII masking helpers for application-layer structured logging.
/// </summary>
public static class LogDataMasker
{
    public const string RedactedValue = "[REDACTED]";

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
}
