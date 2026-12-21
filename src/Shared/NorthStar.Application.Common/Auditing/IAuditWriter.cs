namespace NorthStar.Application.Common.Auditing;

public sealed record AuditEntry(
    string Action,
    string EntityType,
    string EntityId,
    string Result,
    string ActorId,
    string? ActorDisplayName = null,
    string? StaffSessionId = null,
    string? Reason = null,
    IReadOnlyDictionary<string, object?>? BeforeValues = null,
    IReadOnlyDictionary<string, object?>? AfterValues = null,
    string? OperationId = null,
    DateTimeOffset? OccurredAtUtc = null);

public interface IAuditWriter
{
    Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default);
}

public sealed class NullAuditWriter : IAuditWriter
{
    public static readonly NullAuditWriter Instance = new();

    public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;
}
