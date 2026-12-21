using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using NorthStar.Infrastructure.Auth.Tokens;
using Xunit;

namespace NorthStar.Infrastructure.Auth.Tests;

public sealed class RefreshTokenSecretTests
{
    [Fact]
    public void Generated_tokens_are_distinct_and_contain_32_url_safe_random_bytes()
    {
        var tokens = Enumerable.Range(0, 32).Select(_ => RefreshTokenSecret.Generate()).ToArray();

        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
        foreach (var token in tokens)
        {
            Assert.Matches("^[A-Za-z0-9_-]{43}$", token);
            Assert.Equal(32, Base64Url.DecodeFromChars(token).Length);
            Assert.Equal(SHA256.HashData(Encoding.UTF8.GetBytes(token)), RefreshTokenSecret.HashPresentedToken(token));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("éAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void Malformed_or_non_url_safe_tokens_have_no_lookup_hash(string? token) =>
        Assert.Null(RefreshTokenSecret.HashPresentedToken(token));
}
