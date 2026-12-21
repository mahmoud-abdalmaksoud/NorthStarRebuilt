using MediatR;
using NorthStar.Application.Common;

namespace NorthStar.Application.Admin.Audit;

public sealed record AuditEventDto(
    Guid Id,
    DateTimeOffset OccurredAtUtc,
    string ActorId,
    string? ActorDisplayName,
    string? StaffSessionId,
    string Action,
    string EntityType,
    string EntityId,
    string Result,
    string? Reason,
    string? BeforeJson,
    string? AfterJson,
    string? OperationId,
    string? CorrelationId,
    string? TraceId);

public sealed record AuditPagedResult(
    IReadOnlyList<AuditEventDto> Items,
    int Page,
    int PageSize,
    int TotalCount);

public sealed record AuditSearchFilter(
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    string? ActorId = null,
    string? Action = null,
    string? EntityType = null,
    string? EntityId = null,
    string? Result = null,
    string? TraceId = null,
    string? OperationId = null,
    int Page = 1,
    int PageSize = 25);

public interface IAuditReadRepository
{
    Task<AuditPagedResult> SearchAsync(AuditSearchFilter filter, CancellationToken cancellationToken = default);
    Task<AuditEventDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<AuditEventDto>> ExportBatchAsync(AuditSearchFilter filter, int maxRows, CancellationToken cancellationToken = default);
}

public sealed record SearchAuditEventsQuery(AuditSearchFilter Filter) : IRequest<Result<AuditPagedResult>>;
public sealed record GetAuditEventByIdQuery(Guid Id) : IRequest<Result<AuditEventDto>>;
public sealed record ExportAuditEventsQuery(AuditSearchFilter Filter, string ActorId, string? ActorDisplayName, string? StaffSessionId)
    : IRequest<Result<AuditCsvExportDto>>;

public sealed record AuditCsvExportDto(string FileName, string Content, int RowCount);
