using System.Net;
using System.Net.Sockets;

namespace NorthStar.Domain.Products.ValueObjects;

public readonly record struct ProductImageUrl
{
    public const int MaxLength = 2048;

    public string Value { get; }

    private ProductImageUrl(string value) => Value = value;

    public static ProductImageUrl From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var normalized = value.Trim();

        if (normalized.Length > MaxLength ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            IsForbiddenInternalHost(uri))
        {
            throw new ArgumentException("A product image URL must be an absolute public HTTP or HTTPS URL of at most 2048 characters.", nameof(value));
        }

        return new ProductImageUrl(normalized);
    }

    private static bool IsForbiddenInternalHost(Uri uri)
    {
        if (uri.IsLoopback)
            return true;

        var host = uri.IdnHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host) ||
            string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".arpa", StringComparison.OrdinalIgnoreCase) ||
            !host.Contains('.', StringComparison.Ordinal))
        {
            return true;
        }

        if (IPAddress.TryParse(host, out var ip))
        {
            if (ip.IsIPv4MappedToIPv6)
                ip = ip.MapToIPv4();

            if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
                return true;

            if (ip.AddressFamily == AddressFamily.InterNetwork)
            {
                var bytes = ip.GetAddressBytes();
                return bytes[0] == 10 ||
                       bytes[0] == 127 ||
                       bytes[0] == 0 ||
                       (bytes[0] == 169 && bytes[1] == 254) || // Link-local / cloud metadata 169.254.169.254
                       (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                       (bytes[0] == 192 && bytes[1] == 168) ||
                       (bytes[0] == 100 && bytes[1] is >= 64 and <= 127); // CGNAT
            }

            if (ip.AddressFamily == AddressFamily.InterNetworkV6)
            {
                var bytes = ip.GetAddressBytes();
                return ip.IsIPv6LinkLocal ||
                       ip.IsIPv6SiteLocal ||
                       (bytes[0] & 0xFE) == 0xFC; // fc00::/7 Unique Local Address
            }
        }

        return false;
    }

    public override string ToString() => Value;
}

