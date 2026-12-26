using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Orders.Contracts;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;

namespace NorthStar.Api.Orders.Controllers;

[Authorize]
[Route("api/orders")]
public sealed class OrdersController(ISender sender) : OrdersControllerBase
{
    public const string DetailRoute = "Orders.Details";

    [HttpGet]
    [ProducesResponseType<OrdersPagedResult<OrderSummaryDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListMine(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] OrderStatus? status = null) =>
        Respond(await sender.Send(
            new GetCustomerOrdersQuery(CurrentUserId, page, pageSize, status),
            cancellationToken));

    [HttpGet("{orderId:guid}", Name = DetailRoute)]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid orderId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new GetOrderByIdQuery(orderId, CurrentUserId, IsAdmin),
            cancellationToken));

    [HttpPost("{orderId:guid}/cancel")]
    [ProducesResponseType<OrderDetailsDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Cancel(
        Guid orderId,
        [FromBody] CancelOrderRequest request,
        CancellationToken cancellationToken) =>
        Respond(await sender.Send(
            new CancelOrderCommand(orderId, CurrentUserId, CanManageOrders, request.Reason),
            cancellationToken));
}
