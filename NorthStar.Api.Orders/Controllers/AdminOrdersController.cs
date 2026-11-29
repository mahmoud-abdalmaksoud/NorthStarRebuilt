using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Orders.Contracts;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Api.Orders.Controllers;

[Authorize(Policy = AuthPolicies.Admin)]
[Route("api/admin/orders")]
public sealed class AdminOrdersController(ISender sender) : OrdersControllerBase
{
    [HttpGet]
    [ProducesResponseType<OrdersPagedResult<OrderSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? customerId = null,
        [FromQuery] OrderStatus? status = null,
        [FromQuery] string? orderNumber = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null) =>
        Respond(await sender.Send(
            new GetAdminOrdersQuery(new AdminOrderSearch(page, pageSize, customerId, status, orderNumber, fromUtc, toUtc)),
            cancellationToken));

    [HttpPost("{orderId:guid}/process")]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartProcessing(Guid orderId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new StartOrderProcessingCommand(orderId, CurrentUserId), cancellationToken));

    [HttpPost("{orderId:guid}/ship")]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Ship(
        Guid orderId,
        [FromBody] ShipOrderRequest request,
        CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new ShipOrderCommand(orderId, request.Carrier, request.TrackingNumber, CurrentUserId),
            cancellationToken));

    [HttpPost("{orderId:guid}/deliver")]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deliver(Guid orderId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new DeliverOrderCommand(orderId, CurrentUserId), cancellationToken));

    [HttpPost("{orderId:guid}/refund")]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Refund(
        Guid orderId,
        [FromBody] RefundOrderRequest request,
        CancellationToken cancellationToken) =>
        Respond(await sender.Send(new RefundOrderCommand(orderId, request.Reason, CurrentUserId), cancellationToken));
}
