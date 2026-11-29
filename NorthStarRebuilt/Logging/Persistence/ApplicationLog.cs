namespace NorthStarRebuilt.Logging.Persistence;

public sealed class ApplicationLog
{
    public long Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string Level { get; set; } = string.Empty;
    public string? Message { get; set; }
    public string? MessageTemplate { get; set; }
    public string? Exception { get; set; }
    public string? SourceContext { get; set; }
    public string? Application { get; set; }
    public string? Environment { get; set; }
    public string? MachineName { get; set; }
    public int? ThreadId { get; set; }
    public string? UserId { get; set; }
    public string? CorrelationId { get; set; }
    public string? TraceId { get; set; }
    public string? RequestPath { get; set; }
    public string? RequestMethod { get; set; }
    public int? StatusCode { get; set; }
    public double? ElapsedMilliseconds { get; set; }
    public string? Properties { get; set; }
}
