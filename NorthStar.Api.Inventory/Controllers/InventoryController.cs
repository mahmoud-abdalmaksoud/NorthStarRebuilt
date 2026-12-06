using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Common;
using NorthStar.Api.Inventory.Contracts;
using NorthStar.Application.Inventory.Commands;
using NorthStar.Application.Inventory.Queries;

namespace NorthStar.Api.Inventory.Controllers;

[Route("api/inventory")]
[Authorize(Policy = AuthPolicies.Admin)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class InventoryController(ISender sender) : InventoryControllerBase
{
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

    [HttpPost("receive")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Receive([FromBody] ReceiveStockRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ReceiveStockCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
            request.Reason, CurrentActorId, request.ReferenceId, request.LowStockThreshold), cancellationToken));

    [HttpPost("increase")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Increase([FromBody] IncreaseStockRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new IncreaseStockCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
            request.MovementType, request.Reason, CurrentActorId, request.ReferenceId, request.ReferenceType), cancellationToken));

    [HttpPost("decrease")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Decrease([FromBody] DecreaseStockRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new DecreaseStockCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
            request.MovementType, request.Reason, CurrentActorId, request.ReferenceId, request.ReferenceType), cancellationToken));

    [HttpPost("adjust")]
    [ProducesResponseType<StockMutationResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Adjust([FromBody] AdjustStockRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new AdjustStockCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.QuantityDelta,
            request.Reason, CurrentActorId, request.ReferenceId), cancellationToken));

    [HttpPut("threshold")]
    [ProducesResponseType<InventoryItemDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SetThreshold([FromBody] SetLowStockThresholdRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new SetLowStockThresholdCommand(
            request.ProductId, request.ProductVariantId, request.WarehouseId, request.LowStockThreshold), cancellationToken));

    [HttpPost("transfer")]
    [ProducesResponseType<StockTransferResultDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Transfer([FromBody] TransferStockRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new TransferStockCommand(
            request.ProductId, request.ProductVariantId, request.SourceWarehouseId, request.DestinationWarehouseId,
            request.Quantity, request.Reason, CurrentActorId), cancellationToken));
}
