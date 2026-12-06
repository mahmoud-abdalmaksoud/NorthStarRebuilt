namespace NorthStar.Infrastructure.Auth.Tokens;

internal sealed class RefreshTokenOptions
{
    internal const string SectionName = "RefreshTokens";

    public int LifetimeDays { get; init; } = 30;
    public int CleanupRetentionDays { get; init; } = 7;
    public int CleanupIntervalMinutes { get; init; } = 60;
    public bool EnableCleanupWorker { get; init; } = true;
}
