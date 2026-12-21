using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory.Contracts;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Api.Inventory.Controllers;

[Route("api/inventory/reservations")]
[Authorize(Policy = AuthPolicies.InventoryRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InventoryReservationsController(ISender sender) : InventoryControllerBase
{
    public const string DetailRoute = "Inventory.ReservationDetails";

    [Authorize(Policy = AuthPolicies.InventoryReservationsManage)]
    [HttpPost]
    [ProducesResponseType<ReservationDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reserve([FromBody] CreateReservationRequest request, CancellationToken cancellationToken)
    {
        TimeSpan? ttl = request.TimeToLiveMinutes.HasValue
            ? TimeSpan.FromMinutes(request.TimeToLiveMinutes.Value)
            : null;
        var lines = request.Items
            .Select(i => new ReserveStockLineCommand(i.ProductId, i.ProductVariantId, i.Quantity, i.WarehouseId))
            .ToArray();

        var result = await sender.Send(new ReserveStockCommand(request.OrderId, lines, CurrentActorId, ttl), cancellationToken);
        return RespondCreated(result, DetailRoute, value => new { reservationId = value.Id });
    }

    [HttpGet("active")]
    [ProducesResponseType<InventoryPagedResult<ReservationDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListActive(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? orderId = null,
        [FromQuery] Guid? warehouseId = null) =>
        Respond(await sender.Send(new GetActiveReservations(new ActiveReservationSearch(page, pageSize, orderId, warehouseId)), cancellationToken));

    [HttpGet("{reservationId:guid}", Name = DetailRoute)]
    [ProducesResponseType<ReservationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid reservationId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetReservationById(reservationId), cancellationToken));

    [HttpGet("by-order/{orderId:guid}")]
    [ProducesResponseType<IReadOnlyList<ReservationDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByOrder(Guid orderId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetReservationsByOrder(orderId), cancellationToken));

    [Authorize(Policy = AuthPolicies.InventoryReservationsManage)]
    [HttpPost("{reservationId:guid}/release")]
    [ProducesResponseType<ReservationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Release(Guid reservationId, [FromBody] ReleaseReservationRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ReleaseReservationCommand(reservationId, request.Reason, CurrentActorId), cancellationToken));

    [Authorize(Policy = AuthPolicies.InventoryReservationsManage)]
    [HttpPost("{reservationId:guid}/fulfill")]
    [ProducesResponseType<ReservationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Fulfill(Guid reservationId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new FulfillReservationCommand(reservationId, CurrentActorId), cancellationToken));
}
