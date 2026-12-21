using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace NorthStar.Infrastructure.Auth.Tokens;

internal static class RefreshTokenSecret
{
    private const int RandomByteCount = 32;
    private const int EncodedTokenLength = 43;

    internal static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomByteCount));

    internal static (string Token, byte[] Hash) Create()
    {
        var token = Generate();
        return (token, Hash(token));
    }

    internal static bool TryHash(string? token, [NotNullWhen(true)] out byte[]? hash)
    {
        hash = HashPresentedToken(token);
        return hash is not null;
    }

    internal static byte[]? HashPresentedToken(string? token) =>
        token is { Length: EncodedTokenLength } && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            ? Hash(token)
            : null;

    internal static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
