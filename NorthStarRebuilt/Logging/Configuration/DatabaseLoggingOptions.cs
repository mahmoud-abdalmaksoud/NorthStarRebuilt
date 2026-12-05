namespace NorthStarRebuilt.Logging.Configuration;

public sealed class DatabaseLoggingOptions
{
    public const string SectionName = "DatabaseLogging";

    public bool Enabled { get; set; } = true;
    public string ApplicationName { get; set; } = "NorthStar.Api";
    public string TableName { get; set; } = "ApplicationLogs";
    public string SchemaName { get; set; } = "dbo";
    public int BatchPostingLimit { get; set; } = 100;
    public int BatchPeriodSeconds { get; set; } = 2;
    public int QueueLimit { get; set; } = 10_000;
    public int RetryTimeLimitSeconds { get; set; } = 30;
    public bool EagerlyEmitFirstEvent { get; set; } = true;
    public bool UseSqlBulkCopy { get; set; } = true;
    public string MinimumLevel { get; set; } = "Information";
    public int? ConnectTimeoutSeconds { get; set; }
}
