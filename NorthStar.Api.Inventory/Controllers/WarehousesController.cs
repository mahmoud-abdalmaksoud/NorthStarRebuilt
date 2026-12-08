using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory.Contracts;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Api.Inventory.Controllers;

[Route("api/warehouses")]
[Authorize(Policy = AuthPolicies.InventoryRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WarehousesController(ISender sender, IAuditWriter auditWriter) : InventoryControllerBase
{
    public const string DetailRoute = "Inventory.WarehouseDetails";
    private string? CurrentDisplayName => User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim);
    private string? CurrentSessionId => User.FindFirstValue(AuthPolicies.SessionIdClaim);

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateWarehouseRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateWarehouseCommand(
            request.Code, request.Name, request.AddressLine, request.City, request.Country,
            request.StateOrProvince, request.PostalCode), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "inventory.warehouse_created",
                EntityType: "Warehouse",
                EntityId: result.Value.Id.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["code"] = result.Value.Code, ["name"] = result.Value.Name }),
                cancellationToken);
        }
        return RespondCreated(result, DetailRoute, value => new { warehouseId = value.Id });
    }

    [HttpGet]
    [ProducesResponseType<InventoryPagedResult<WarehouseDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] bool? isActive = null) =>
        Respond(await sender.Send(new GetWarehouses(new WarehouseSearch(page, pageSize, isActive)), cancellationToken));

    [HttpGet("{warehouseId:guid}", Name = DetailRoute)]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid warehouseId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetWarehouseById(warehouseId), cancellationToken));

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPut("{warehouseId:guid}")]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid warehouseId, [FromBody] UpdateWarehouseRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new UpdateWarehouseCommand(
            warehouseId, request.Code, request.Name, request.AddressLine, request.City, request.Country,
            request.StateOrProvince, request.PostalCode), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "inventory.warehouse_updated",
                EntityType: "Warehouse",
                EntityId: warehouseId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["code"] = result.Value.Code, ["name"] = result.Value.Name }),
                cancellationToken);
        }
        return Respond(result);
    }

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPut("{warehouseId:guid}/status")]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetStatus(Guid warehouseId, [FromBody] WarehouseStatusRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SetWarehouseActiveCommand(warehouseId, request.IsActive), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "inventory.warehouse_status_changed",
                EntityType: "Warehouse",
                EntityId: warehouseId.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["isActive"] = request.IsActive }),
                cancellationToken);
        }
        return Respond(result);
    }

    [HttpGet("{warehouseId:guid}/inventory")]
    [ProducesResponseType<InventoryPagedResult<InventoryItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInventory(
        Guid warehouseId,
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20) =>
        Respond(await sender.Send(new GetInventoryByWarehouse(warehouseId, page, pageSize), cancellationToken));
}
