namespace NorthStarRebuilt.Logging.Configuration;

public sealed class LogRetentionOptions
{
    public const string SectionName = "LogRetention";

    public bool Enabled { get; set; } = true;
    public int RetentionDays { get; set; } = 30;
    public int CleanupIntervalMinutes { get; set; } = 60;
    public int BatchSize { get; set; } = 1000;
    public int MaxBatchesPerRun { get; set; } = 50;
    public int CommandTimeoutSeconds { get; set; } = 30;

    public bool IsValid() =>
        RetentionDays >= 1 &&
        CleanupIntervalMinutes >= 1 &&
        BatchSize is >= 10 and <= 50_000 &&
        MaxBatchesPerRun >= 1 &&
        CommandTimeoutSeconds is >= 5 and <= 300;
}
