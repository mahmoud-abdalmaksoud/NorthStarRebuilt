using System.Security.Claims;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.Audit;

namespace NorthStar.Api.Admin.Controllers;

[ApiController]
[Route("api/admin/audit")]
[Authorize(Policy = AuthPolicies.AuditRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class AdminAuditController(ISender sender) : ControllerBase
{
    private string CurrentActorId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;
    private string? CurrentDisplayName => User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim);
    private string? CurrentSessionId => User.FindFirstValue(AuthPolicies.SessionIdClaim);

    [HttpGet]
    [ProducesResponseType<AuditPagedResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] string? actorId,
        [FromQuery] string? action,
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] string? result,
        [FromQuery] string? traceId,
        [FromQuery] string? operationId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var filter = new AuditSearchFilter(fromUtc, toUtc, actorId, action, entityType, entityId, result, traceId, operationId, page, pageSize);
        var queryResult = await sender.Send(new SearchAuditEventsQuery(filter), cancellationToken);
        return queryResult.IsSuccess
            ? Ok(queryResult.Value)
            : ApiHttpErrors.FromApplication(HttpContext, queryResult.Errors);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType<AuditEventDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetAuditEventByIdQuery(id), cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.AuditExport)]
    [HttpGet("export")]
    [Produces("text/csv")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Export(
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] string? actorId,
        [FromQuery] string? action,
        [FromQuery] string? entityType,
        [FromQuery] string? entityId,
        [FromQuery] string? result,
        [FromQuery] string? traceId,
        [FromQuery] string? operationId,
        CancellationToken cancellationToken = default)
    {
        var filter = new AuditSearchFilter(fromUtc, toUtc, actorId, action, entityType, entityId, result, traceId, operationId, 1, 100);
        var exportResult = await sender.Send(
            new ExportAuditEventsQuery(filter, CurrentActorId, CurrentDisplayName, CurrentSessionId),
            cancellationToken);
        if (!exportResult.IsSuccess)
            return ApiHttpErrors.FromApplication(HttpContext, exportResult.Errors);

        var bytes = Encoding.UTF8.GetBytes(exportResult.Value.Content);
        return File(bytes, "text/csv; charset=utf-8", exportResult.Value.FileName);
    }
}
