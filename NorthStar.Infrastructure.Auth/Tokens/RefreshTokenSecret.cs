using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace NorthStar.Infrastructure.Auth.Tokens;

internal static class RefreshTokenSecret
{
    private const int RandomByteCount = 32;
    private const int EncodedTokenLength = 43;

    internal static string Generate() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(RandomByteCount));

    internal static byte[]? HashPresentedToken(string? token) =>
        token is { Length: EncodedTokenLength } && token.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
            ? Hash(token)
            : null;

    internal static byte[] Hash(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
