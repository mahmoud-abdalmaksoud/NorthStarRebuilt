using System.Security.Claims;
using System.Text.Json;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory.Contracts;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Api.Inventory.Controllers;

public sealed record ApplyReconciliationRequest(Guid BatchId, Guid TargetWarehouseId);

[Route("api/inventory")]
[Authorize(Policy = AuthPolicies.InventoryRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InventoryController(
    ISender sender,
    IInventoryReportingService reporting,
    IInventoryIdempotencyStore idempotency,
    IAuditWriter auditWriter) : InventoryControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private string? CurrentDisplayName => User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim);
    private string? CurrentSessionId => User.FindFirstValue(AuthPolicies.SessionIdClaim);

    [HttpGet("{productId:guid}/availability")]
    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CatalogSearchRateLimit)]
    [ProducesResponseType<ProductAvailabilityDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetAvailability(Guid productId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetAvailableStock(productId), cancellationToken));

    [HttpGet]
    [ProducesResponseType<InventoryPagedResult<InventoryItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] InventoryListQueryRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetInventoryItems(request.ToSearch()), cancellationToken));

    [HttpGet("{productId:guid}")]
    [ProducesResponseType<ProductInventoryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetByProduct(Guid productId, [FromQuery] Guid? productVariantId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetInventoryByProduct(productId, productVariantId), cancellationToken));

    [HttpGet("movements")]
    [ProducesResponseType<InventoryPagedResult<StockMovementDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListMovements([FromQuery] StockMovementQueryRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetStockMovements(request.ToSearch()), cancellationToken));

    [HttpGet("{productId:guid}/movements")]
    [ProducesResponseType<InventoryPagedResult<StockMovementDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListProductMovements(Guid productId, [FromQuery] StockMovementQueryRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetStockMovements(request.ToSearch(productId)), cancellationToken));

    [HttpGet("low-stock")]
    [ProducesResponseType<InventoryPagedResult<LowStockItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListLowStock(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? warehouseId = null,
        [FromQuery] bool includeOutOfStock = true) =>
        Respond(await sender.Send(new GetLowStockItems(new LowStockSearch(page, pageSize, warehouseId, includeOutOfStock)), cancellationToken));

    [HttpGet("out-of-stock")]
    [ProducesResponseType<InventoryPagedResult<InventoryItemDto>>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListOutOfStock(
        CancellationToken cancellationToken,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] Guid? warehouseId = null) =>
        Respond(await sender.Send(new GetOutOfStockItems(new OutOfStockSearch(page, pageSize, warehouseId)), cancellationToken));

    [HttpGet("alerts/summary")]
    [ProducesResponseType<InventoryAlertsSummaryDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AlertsSummary([FromQuery] Guid? warehouseId = null, CancellationToken cancellationToken = default) =>
        Ok(await reporting.GetAlertsSummaryAsync(warehouseId, cancellationToken));

    [HttpGet("reconciliation/preview")]
    [ProducesResponseType<InventoryReconciliationPreviewDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> PreviewReconciliation([FromQuery] Guid? targetWarehouseId = null, CancellationToken cancellationToken = default) =>
        Ok(await reporting.PreviewReconciliationAsync(targetWarehouseId, cancellationToken));

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("reconciliation/apply")]
    [ProducesResponseType<InventoryReconciliationApplyResultDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ApplyReconciliation([FromBody] ApplyReconciliationRequest request, CancellationToken cancellationToken = default) =>
        Respond(await reporting.ApplyReconciliationAsync(
            request.BatchId, request.TargetWarehouseId, CurrentActorId, CurrentDisplayName, CurrentSessionId, cancellationToken));

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("receive")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Receive(
        [FromBody] ReceiveStockRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        ExecuteIdempotentStockAsync(
            "receive",
            idempotencyKey,
            () => sender.Send(new ReceiveStockCommand(
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
                request.Reason, CurrentActorId, request.ReferenceId, request.LowStockThreshold), cancellationToken),
            "inventory.stock_received",
            request.ProductId.ToString("D"),
            request.Reason,
            new Dictionary<string, object?> { ["warehouseId"] = request.WarehouseId.ToString("D"), ["quantity"] = request.Quantity },
            cancellationToken);

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("increase")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Increase(
        [FromBody] IncreaseStockRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        ExecuteIdempotentStockAsync(
            "increase",
            idempotencyKey,
            () => sender.Send(new IncreaseStockCommand(
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
                request.MovementType, request.Reason, CurrentActorId, request.ReferenceId, request.ReferenceType), cancellationToken),
            "inventory.stock_increased",
            request.ProductId.ToString("D"),
            request.Reason,
            new Dictionary<string, object?> { ["warehouseId"] = request.WarehouseId.ToString("D"), ["quantity"] = request.Quantity },
            cancellationToken);

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("decrease")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Decrease(
        [FromBody] DecreaseStockRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        ExecuteIdempotentStockAsync(
            "decrease",
            idempotencyKey,
            () => sender.Send(new DecreaseStockCommand(
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
                request.MovementType, request.Reason, CurrentActorId, request.ReferenceId, request.ReferenceType), cancellationToken),
            "inventory.stock_decreased",
            request.ProductId.ToString("D"),
            request.Reason,
            new Dictionary<string, object?> { ["warehouseId"] = request.WarehouseId.ToString("D"), ["quantity"] = request.Quantity },
            cancellationToken);

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("adjust")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Adjust(
        [FromBody] AdjustStockRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        ExecuteIdempotentStockAsync(
            "adjust",
            idempotencyKey,
            () => sender.Send(new AdjustStockCommand(
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.QuantityDelta,
                request.Reason, CurrentActorId, request.ReferenceId), cancellationToken),
            "inventory.stock_adjusted",
            request.ProductId.ToString("D"),
            request.Reason,
            new Dictionary<string, object?> { ["warehouseId"] = request.WarehouseId.ToString("D"), ["delta"] = request.QuantityDelta },
            cancellationToken);

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPut("threshold")]
    [ProducesResponseType<InventoryItemDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SetThreshold([FromBody] SetLowStockThresholdRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new SetLowStockThresholdCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.LowStockThreshold), cancellationToken);
        if (result.IsSuccess)
        {
            await auditWriter.WriteAsync(new AuditEntry(
                Action: "inventory.threshold_updated",
                EntityType: "InventoryItem",
                EntityId: result.Value.Id.ToString("D"),
                Result: "Succeeded",
                ActorId: CurrentActorId,
                ActorDisplayName: CurrentDisplayName,
                StaffSessionId: CurrentSessionId,
                AfterValues: new Dictionary<string, object?> { ["lowStockThreshold"] = request.LowStockThreshold }), cancellationToken);
        }
        return Respond(result);
    }

    [Authorize(Policy = AuthPolicies.InventoryManage)]
    [HttpPost("transfer")]
    [ProducesResponseType<StockTransferResultDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> Transfer(
        [FromBody] TransferStockRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken cancellationToken = default) =>
        ExecuteIdempotentStockAsync(
            "transfer",
            idempotencyKey,
            () => sender.Send(new TransferStockCommand(
                request.ProductId, request.ProductVariantId, request.SourceWarehouseId, request.DestinationWarehouseId,
                request.Quantity, request.Reason, CurrentActorId), cancellationToken),
            "inventory.stock_transferred",
            request.ProductId.ToString("D"),
            request.Reason,
            new Dictionary<string, object?>
            {
                ["sourceWarehouseId"] = request.SourceWarehouseId.ToString("D"),
                ["destinationWarehouseId"] = request.DestinationWarehouseId.ToString("D"),
                ["quantity"] = request.Quantity
            },
            cancellationToken);

    private async Task<IActionResult> ExecuteIdempotentStockAsync<T>(
        string scope,
        string? idempotencyKey,
        Func<Task<NorthStar.Application.Common.Result<T>>> action,
        string auditAction,
        string entityId,
        string? reason,
        IReadOnlyDictionary<string, object?> metadata,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var cached = await idempotency.TryGetCompletedPayloadAsync(scope, idempotencyKey, cancellationToken);
            if (cached is not null)
                return Content(cached, "application/json");
        }

        var result = await action();
        if (!result.IsSuccess)
            return Respond(result);

        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var serialized = JsonSerializer.Serialize(result.Value, JsonOptions);
            await idempotency.RecordCompletedAsync(scope, idempotencyKey, serialized, cancellationToken);
        }

        await auditWriter.WriteAsync(new AuditEntry(
            Action: auditAction,
            EntityType: "InventoryItem",
            EntityId: entityId,
            Result: "Succeeded",
            ActorId: CurrentActorId,
            ActorDisplayName: CurrentDisplayName,
            StaffSessionId: CurrentSessionId,
            Reason: reason,
            OperationId: idempotencyKey,
            AfterValues: metadata), cancellationToken);

        return Ok(result.Value);
    }
}
