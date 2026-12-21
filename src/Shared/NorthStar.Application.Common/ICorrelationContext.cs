namespace NorthStar.Application.Common;

/// <summary>
/// Provides access to the active request correlation and user context within the current DI scope
/// and asynchronous execution flow.
/// </summary>
public interface ICorrelationContext
{
    string CorrelationId { get; }
    string? TraceId { get; }
    string? UserId { get; }
}

/// <summary>
/// Scoped correlation context backed by <see cref="AsyncLocal{T}"/> so correlation metadata flows
/// across asynchronous continuations without coupling application code to ASP.NET Core or Serilog.
/// </summary>
public sealed class CorrelationContext : ICorrelationContext
{
    private static readonly AsyncLocal<CorrelationSnapshot?> Ambient = new();

    private string? _correlationId;
    private string? _traceId;
    private string? _userId;

    public static string? CurrentCorrelationId => Ambient.Value?.CorrelationId;
    public static string? CurrentTraceId => Ambient.Value?.TraceId;
    public static string? CurrentUserId => Ambient.Value?.UserId;

    public string CorrelationId => _correlationId ?? Ambient.Value?.CorrelationId ?? string.Empty;
    public string? TraceId => _traceId ?? Ambient.Value?.TraceId;
    public string? UserId => _userId ?? Ambient.Value?.UserId;

    public IDisposable BeginScope(string correlationId, string? traceId = null, string? userId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(correlationId);

        var previous = Ambient.Value;
        _correlationId = correlationId;
        _traceId = traceId;
        _userId = userId;
        Ambient.Value = new CorrelationSnapshot(correlationId, traceId, userId);

        return new ScopeReset(previous);
    }

    public void SetUserId(string? userId)
    {
        _userId = string.IsNullOrWhiteSpace(userId) ? null : userId;
        var current = Ambient.Value;
        if (current is not null)
        {
            Ambient.Value = current with { UserId = _userId };
        }
    }

    private sealed record CorrelationSnapshot(string CorrelationId, string? TraceId, string? UserId);

    private sealed class ScopeReset(CorrelationSnapshot? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Ambient.Value = previous;
        }
    }
}
