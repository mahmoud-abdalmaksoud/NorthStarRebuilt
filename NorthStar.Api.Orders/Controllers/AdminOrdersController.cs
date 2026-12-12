using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Api.Orders.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Orders.Commands;
using NorthStar.Application.Orders.Queries;
using NorthStar.Domain.Orders.Enums;
using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Api.Orders.Controllers;

[Authorize(Policy = AuthPolicies.OrdersRead)]
[Route("api/admin/orders")]
public sealed class AdminOrdersController(
    ISender sender,
    IAdminOrdersService adminOrders,
    IOrdersReportingService reporting) : OrdersControllerBase
{
    private OrderStaffActor CurrentActor => new(
        CurrentUserId,
        User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
        User.FindFirstValue(AuthPolicies.SessionIdClaim));

    [HttpGet]
    [ProducesResponseType<OrdersPagedResult<AdminOrderListItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? customerId = null,
        [FromQuery] OrderStatus? status = null,
        [FromQuery] PaymentStatus? paymentStatus = null,
        [FromQuery] string? orderNumber = null,
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] decimal? minTotal = null,
        [FromQuery] decimal? maxTotal = null,
        [FromQuery] bool attentionOnly = false,
        [FromQuery] string? attentionReason = null,
        [FromQuery] string? sortBy = "createdAt",
        [FromQuery] bool sortDesc = true,
        [FromQuery] PaymentMethod? paymentMethod = null)
    {
        var validationError = ValidateListInput(page, pageSize, orderNumber, fromUtc, toUtc);
        if (validationError is not null)
            return validationError;

        return Ok(await adminOrders.ListAsync(new AdminOrderListFilter(
            Page: page,
            PageSize: pageSize,
            Search: orderNumber,
            CustomerId: customerId,
            Status: status,
            PaymentStatus: paymentStatus,
            FromUtc: fromUtc,
            ToUtc: toUtc,
            MinTotal: minTotal,
            MaxTotal: maxTotal,
            AttentionOnly: attentionOnly,
            AttentionReason: attentionReason,
            SortBy: sortBy,
            SortDesc: sortDesc,
            PaymentMethod: paymentMethod), cancellationToken));
    }

    [HttpPost("search")]
    [ProducesResponseType<OrdersPagedResult<AdminOrderListItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search(
        [FromBody] AdminOrderSearchRequest request,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateListInput(request.Page, request.PageSize, null, request.FromUtc, request.ToUtc);
        if (validationError is not null)
            return validationError;

        return Ok(await adminOrders.ListAsync(new AdminOrderListFilter(
            Page: request.Page,
            PageSize: request.PageSize,
            Search: request.Search,
            CustomerQuery: request.CustomerQuery,
            CustomerId: request.CustomerId,
            Status: request.Status,
            PaymentStatus: request.PaymentStatus,
            FromUtc: request.FromUtc,
            ToUtc: request.ToUtc,
            MinTotal: request.MinTotal,
            MaxTotal: request.MaxTotal,
            AttentionOnly: request.AttentionOnly,
            AttentionReason: request.AttentionReason,
            SortBy: request.SortBy,
            SortDesc: request.SortDesc,
            PaymentMethod: request.PaymentMethod), cancellationToken));
    }

    private IActionResult? ValidateListInput(int page, int pageSize, string? orderNumber, DateTime? fromUtc, DateTime? toUtc)
    {
        var errors = new List<ApiError>();
        if (page < 1 || page > int.MaxValue / 100)
            errors.Add(new ApiError("orders.validation", $"Page must be between 1 and {int.MaxValue / 100}.", "page"));
        if (pageSize < 1 || pageSize > 100)
            errors.Add(new ApiError("orders.validation", "PageSize must be between 1 and 100.", "pageSize"));
        if (!string.IsNullOrWhiteSpace(orderNumber))
        {
            var trimmed = orderNumber.Trim();
            if (trimmed.Length > OrderNumber.MaxLength || !trimmed.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'))
                errors.Add(new ApiError("orders.validation", "OrderNumber may contain only ASCII letters, digits, and hyphens.", "orderNumber"));
        }
        if (fromUtc.HasValue && toUtc.HasValue && fromUtc > toUtc)
            errors.Add(new ApiError("orders.validation", "FromUtc must be earlier than or equal to ToUtc.", "fromUtc"));

        return errors.Count > 0 ? ApiHttpErrors.Response(HttpContext, StatusCodes.Status400BadRequest, errors) : null;
    }

    [HttpGet("attention/summary")]
    [ProducesResponseType<OrderAttentionSummaryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AttentionSummary(
        [FromQuery] int attentionLimit = 10,
        [FromQuery] int recentLimit = 8,
        CancellationToken cancellationToken = default) =>
        Ok(await reporting.GetAttentionSummaryAsync(attentionLimit, recentLimit, cancellationToken));

    [HttpGet("{orderId:guid}")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid orderId, CancellationToken cancellationToken)
    {
        var detail = await adminOrders.GetDetailAsync(orderId, cancellationToken);
        if (detail is null)
            return ApiHttpErrors.Response(HttpContext, 404, [new ApiError("orders.not_found", "Order was not found.")]);

        if (!string.IsNullOrWhiteSpace(detail.Version))
            Response.Headers.ETag = $"\"{detail.Version}\"";
        return Ok(detail);
    }

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/process")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> StartProcessing(
        Guid orderId,
        [FromHeader(Name = "If-Match")] string? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        RespondWithEtag(await adminOrders.ProcessOrderAsync(orderId, ifMatch, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/shipments/{shipmentId:guid}/dispatch")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DispatchShipment(
        Guid orderId,
        Guid shipmentId,
        [FromBody] DispatchShipmentRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        RespondWithEtag(await adminOrders.DispatchShipmentAsync(
            orderId,
            shipmentId,
            new DispatchShipmentInput(request.Carrier, request.TrackingNumber, request.UntrackedReason, ifMatch),
            CurrentActor,
            cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/shipments/{shipmentId:guid}/deliver")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> DeliverShipment(
        Guid orderId,
        Guid shipmentId,
        [FromHeader(Name = "If-Match")] string? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        RespondWithEtag(await adminOrders.DeliverShipmentAsync(orderId, shipmentId, ifMatch, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/ship")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Ship(
        Guid orderId,
        [FromBody] ShipOrderRequest request,
        CancellationToken cancellationToken) =>
        RespondWithEtag(await adminOrders.ShipOrderLegacyAsync(orderId, request.Carrier, request.TrackingNumber, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/deliver")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Deliver(Guid orderId, CancellationToken cancellationToken) =>
        RespondWithEtag(await adminOrders.DeliverOrderLegacyAsync(orderId, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/cancel")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CancelPending(
        Guid orderId,
        [FromBody] CancelOrderRequest request,
        [FromHeader(Name = "If-Match")] string? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        RespondWithEtag(await adminOrders.CancelPendingOrderAsync(orderId, request.Reason, ifMatch, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/confirm-cod-payment")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ConfirmCodPayment(
        Guid orderId,
        [FromBody] ConfirmCodPaymentRequest? request = null,
        [FromHeader(Name = "If-Match")] string? ifMatch = null,
        CancellationToken cancellationToken = default) =>
        RespondWithEtag(await adminOrders.ConfirmCashOnDeliveryPaymentAsync(
            orderId,
            request?.Notes,
            ifMatch,
            CurrentActor,
            cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/follow-ups/{followUpId:guid}/retry")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RetryFollowUp(
        Guid orderId,
        Guid followUpId,
        CancellationToken cancellationToken) =>
        RespondWithEtag(await adminOrders.RetryFollowUpAsync(orderId, followUpId, CurrentActor, cancellationToken));

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/notes")]
    [ProducesResponseType<AdminOrderNoteDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> AddNote(
        Guid orderId,
        [FromBody] AddOrderNoteRequest request,
        CancellationToken cancellationToken)
    {
        var result = await adminOrders.AddNoteAsync(orderId, request.Body, CurrentActor, cancellationToken);
        if (!result.IsSuccess) return Respond(result);
        return Created($"/api/admin/orders/{orderId:D}", result.Value);
    }

    [Authorize(Policy = AuthPolicies.OrdersManage)]
    [HttpPost("{orderId:guid}/returns")]
    [ProducesResponseType<AdminOrderReturnDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordReturn(
        Guid orderId,
        [FromBody] RecordOrderReturnRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default)
    {
        var key = !string.IsNullOrWhiteSpace(idempotencyKey)
            ? idempotencyKey
            : (!string.IsNullOrWhiteSpace(request.IdempotencyKey) ? request.IdempotencyKey : Guid.NewGuid().ToString("N"));

        var result = await adminOrders.RecordReturnAsync(
            orderId,
            new RecordOrderReturnInput(
                request.Reason,
                key,
                request.Items.Select(i => new RecordOrderReturnLineInput(i.OrderItemId, i.Quantity, i.Condition, i.DestinationWarehouseId)).ToArray()),
            CurrentActor,
            cancellationToken);

        if (!result.IsSuccess) return Respond(result);
        return Created($"/api/admin/orders/{orderId:D}", result.Value);
    }

    [Authorize(Policy = AuthPolicies.OrdersRefund)]
    [HttpPost("{orderId:guid}/refund")]
    [ProducesResponseType<AdminOrderDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Refund(
        Guid orderId,
        [FromBody] RefundOrderRequest request,
        CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RefundOrderCommand(orderId, request.Reason, CurrentUserId), cancellationToken);
        if (!result.IsSuccess) return Respond(result);

        await adminOrders.RecordRefundTimelineAsync(orderId, request.Reason, CurrentActor, cancellationToken);
        var detail = await adminOrders.GetDetailAsync(orderId, cancellationToken);
        return detail is null ? Ok(result.Value) : RespondWithEtag(Result<AdminOrderDetailDto>.Success(detail));
    }

    private IActionResult RespondWithEtag(Result<AdminOrderDetailDto> result)
    {
        if (!result.IsSuccess) return Respond(result);
        if (!string.IsNullOrWhiteSpace(result.Value.Version))
            Response.Headers.ETag = $"\"{result.Value.Version}\"";
        return Ok(result.Value);
    }
}
