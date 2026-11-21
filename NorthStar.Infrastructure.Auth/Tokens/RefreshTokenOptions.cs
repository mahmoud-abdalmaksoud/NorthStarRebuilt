namespace NorthStar.Infrastructure.Auth.Tokens;

internal sealed class RefreshTokenOptions
{
    internal const string SectionName = "RefreshTokens";

    public int LifetimeDays { get; init; } = 30;
}
