using MediatR;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;

namespace NorthStar.Application.Admin.Audit;

internal sealed class SearchAuditEventsHandler(IAuditReadRepository repository)
    : IRequestHandler<SearchAuditEventsQuery, Result<AuditPagedResult>>
{
    public async Task<Result<AuditPagedResult>> Handle(SearchAuditEventsQuery request, CancellationToken cancellationToken)
    {
        var page = Math.Max(1, request.Filter.Page);
        var pageSize = Math.Clamp(request.Filter.PageSize, 1, 100);
        var normalized = request.Filter with { Page = page, PageSize = pageSize };
        var result = await repository.SearchAsync(normalized, cancellationToken);
        return Result<AuditPagedResult>.Success(result);
    }
}

internal sealed class GetAuditEventByIdHandler(IAuditReadRepository repository)
    : IRequestHandler<GetAuditEventByIdQuery, Result<AuditEventDto>>
{
    public async Task<Result<AuditEventDto>> Handle(GetAuditEventByIdQuery request, CancellationToken cancellationToken)
    {
        var item = await repository.GetByIdAsync(request.Id, cancellationToken);
        return item is null
            ? Result<AuditEventDto>.Failure(new Error("admin.audit_not_found", "Audit event was not found.", ErrorKind.NotFound))
            : Result<AuditEventDto>.Success(item);
    }
}

internal sealed class ExportAuditEventsHandler(IAuditReadRepository repository, IAuditWriter auditWriter, TimeProvider timeProvider)
    : IRequestHandler<ExportAuditEventsQuery, Result<AuditCsvExportDto>>
{
    private const int MaxExportRows = 5000;

    public async Task<Result<AuditCsvExportDto>> Handle(ExportAuditEventsQuery request, CancellationToken cancellationToken)
    {
        var items = await repository.ExportBatchAsync(request.Filter, MaxExportRows, cancellationToken);
        string[] headers =
        [
            "EventId", "OccurredAtUtc", "ActorId", "ActorDisplayName", "Action",
            "EntityType", "EntityId", "Result", "Reason", "OperationId", "TraceId"
        ];

        var rows = items.Select(item => (IReadOnlyList<string?>)
        [
            item.Id.ToString("D"),
            item.OccurredAtUtc.ToString("O"),
            item.ActorId,
            item.ActorDisplayName,
            item.Action,
            item.EntityType,
            item.EntityId,
            item.Result,
            item.Reason,
            item.OperationId,
            item.TraceId
        ]);

        var csv = CsvSanitizer.BuildCsv(headers, rows);
        var now = timeProvider.GetUtcNow();
        var fileName = $"northstar-audit-{now:yyyyMMdd-HHmmss}Z.csv";

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "audit.exported",
            EntityType: "AuditLog",
            EntityId: "export",
            Result: "Succeeded",
            ActorId: request.ActorId,
            ActorDisplayName: request.ActorDisplayName,
            StaffSessionId: request.StaffSessionId,
            AfterValues: new Dictionary<string, object?>
            {
                ["rowCount"] = items.Count,
                ["fromUtc"] = request.Filter.FromUtc?.ToString("O"),
                ["toUtc"] = request.Filter.ToUtc?.ToString("O"),
                ["actionFilter"] = request.Filter.Action,
                ["entityTypeFilter"] = request.Filter.EntityType
            }), cancellationToken);

        return Result<AuditCsvExportDto>.Success(new AuditCsvExportDto(fileName, csv, items.Count));
    }
}
