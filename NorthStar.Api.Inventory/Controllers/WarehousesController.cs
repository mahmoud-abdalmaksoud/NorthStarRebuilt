using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory.Contracts;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Api.Inventory.Controllers;

[Route("api/warehouses")]
[Authorize(Policy = AuthPolicies.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class WarehousesController(ISender sender) : InventoryControllerBase
{
    public const string DetailRoute = "Inventory.WarehouseDetails";

    [HttpPost]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Create([FromBody] CreateWarehouseRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CreateWarehouseCommand(
            request.Code, request.Name, request.AddressLine, request.City, request.Country,
            request.StateOrProvince, request.PostalCode), cancellationToken);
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

    [HttpPut("{warehouseId:guid}")]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Update(Guid warehouseId, [FromBody] UpdateWarehouseRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new UpdateWarehouseCommand(
            warehouseId, request.Code, request.Name, request.AddressLine, request.City, request.Country,
            request.StateOrProvince, request.PostalCode), cancellationToken));

    [HttpPut("{warehouseId:guid}/status")]
    [ProducesResponseType<WarehouseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetStatus(Guid warehouseId, [FromBody] WarehouseStatusRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new SetWarehouseActiveCommand(warehouseId, request.IsActive), cancellationToken));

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
