using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Commands;

// --- Receive Stock ---

public sealed record ReceiveStockCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int Quantity,
    string Reason,
    string ActorId,
    Guid? ReferenceId = null,
    int? LowStockThreshold = null) : InventoryRequest<StockMutationResultDto>;

public sealed class ReceiveStockCommandValidator : AbstractValidator<ReceiveStockCommand>
{
    public ReceiveStockCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.Quantity).GreaterThan(0);
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
        RuleFor(c => c.ReferenceId).NotEqual(Guid.Empty);
        RuleFor(c => c.LowStockThreshold).GreaterThanOrEqualTo(0).When(c => c.LowStockThreshold.HasValue);
    }
}

public sealed class ReceiveStockCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository items,
    IStockMovementRepository movements,
    CatalogProductVerifier catalogVerifier,
    TimeProvider timeProvider,
    ILogger<ReceiveStockCommandHandler>? logger = null) : IRequestHandler<ReceiveStockCommand, Result<StockMutationResultDto>>
{
    private readonly ILogger<ReceiveStockCommandHandler> _logger = logger ?? NullLogger<ReceiveStockCommandHandler>.Instance;

    public async Task<Result<StockMutationResultDto>> Handle(ReceiveStockCommand request, CancellationToken cancellationToken)
    {
        var catalogCheck = await catalogVerifier.VerifyExistsAsync(request.ProductId, request.ProductVariantId, cancellationToken);
        if (!catalogCheck.IsSuccess)
        {
            _logger.LogWarning(
                "Inventory stock receipt failed catalog verification. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.ProductVariantId, request.WarehouseId,
                string.Join(",", catalogCheck.Errors.Select(e => e.Code)));
            return Result<StockMutationResultDto>.Failure(catalogCheck.Errors);
        }

        var result = await executor.ExecuteAsync(async ct =>
        {
            var warehouseId = WarehouseId.From(request.WarehouseId);
            var warehouse = await warehouses.GetByIdAsync(warehouseId, ct);
            if (warehouse is null)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.WarehouseNotFound);
            if (!warehouse.IsActive)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.WarehouseInactive);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var item = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId, warehouseId, ct);
            if (item is null)
            {
                item = InventoryItem.Create(InventoryItemId.New(), request.ProductId, request.ProductVariantId,
                    warehouseId, now, request.LowStockThreshold);
                items.Add(item);
            }
            else if (request.LowStockThreshold.HasValue)
            {
                item.SetLowStockThreshold(request.LowStockThreshold, now);
            }

            if ((long)item.OnHandQuantity + request.Quantity > int.MaxValue)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.StockOverflow);

            var movement = item.ReceiveStock(request.Quantity, StockActor.From(request.ActorId),
                request.Reason, now, request.ReferenceId, StockReferenceType.PurchaseReceipt);
            movements.Add(movement);

            return Result<StockMutationResultDto>.Success(MapResult(item, movement));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock received. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, Quantity={Quantity}, OnHand={OnHand}, Available={Available}",
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.Quantity,
                result.Value.OnHandQuantity, result.Value.AvailableQuantity);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock receipt failed. ProductId={ProductId}, WarehouseId={WarehouseId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.WarehouseId, request.Quantity, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }

    internal static StockMutationResultDto MapResult(InventoryItem item, StockMovement movement) => new(
        item.Id.Value,
        item.ProductId,
        item.ProductVariantId,
        item.WarehouseId.Value,
        item.OnHandQuantity,
        item.ReservedQuantity,
        item.AvailableQuantity,
        movement.Id.Value);
}

// --- Increase Stock (StockIn / Return) ---

public sealed record IncreaseStockCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int Quantity,
    StockMovementType MovementType,
    string Reason,
    string ActorId,
    Guid? ReferenceId = null,
    StockReferenceType ReferenceType = StockReferenceType.None) : InventoryRequest<StockMutationResultDto>;

public sealed class IncreaseStockCommandValidator : AbstractValidator<IncreaseStockCommand>
{
    public IncreaseStockCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.Quantity).GreaterThan(0);
        RuleFor(c => c.MovementType)
            .Must(t => t is StockMovementType.StockIn or StockMovementType.Return)
            .WithMessage("IncreaseStock only supports StockIn or Return movement types.");
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
        RuleFor(c => c.ReferenceId).NotEqual(Guid.Empty);
        RuleFor(c => c.ReferenceType).IsInEnum();
    }
}

public sealed class IncreaseStockCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository items,
    IStockMovementRepository movements,
    CatalogProductVerifier catalogVerifier,
    TimeProvider timeProvider,
    ILogger<IncreaseStockCommandHandler>? logger = null) : IRequestHandler<IncreaseStockCommand, Result<StockMutationResultDto>>
{
    private readonly ILogger<IncreaseStockCommandHandler> _logger = logger ?? NullLogger<IncreaseStockCommandHandler>.Instance;

    public async Task<Result<StockMutationResultDto>> Handle(IncreaseStockCommand request, CancellationToken cancellationToken)
    {
        var catalogCheck = await catalogVerifier.VerifyExistsAsync(request.ProductId, request.ProductVariantId, cancellationToken);
        if (!catalogCheck.IsSuccess)
        {
            _logger.LogWarning(
                "Inventory stock increase failed catalog verification. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.ProductVariantId, request.WarehouseId,
                string.Join(",", catalogCheck.Errors.Select(e => e.Code)));
            return Result<StockMutationResultDto>.Failure(catalogCheck.Errors);
        }

        var result = await executor.ExecuteAsync(async ct =>
        {
            var warehouseId = WarehouseId.From(request.WarehouseId);
            var warehouse = await warehouses.GetByIdAsync(warehouseId, ct);
            if (warehouse is null)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.WarehouseNotFound);
            if (!warehouse.IsActive)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.WarehouseInactive);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var item = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId, warehouseId, ct);
            if (item is null)
            {
                item = InventoryItem.Create(InventoryItemId.New(), request.ProductId, request.ProductVariantId, warehouseId, now);
                items.Add(item);
            }

            if ((long)item.OnHandQuantity + request.Quantity > int.MaxValue)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.StockOverflow);

            var movement = item.IncreaseStock(request.Quantity, request.MovementType, StockActor.From(request.ActorId),
                request.Reason, now, request.ReferenceId, request.ReferenceType);
            movements.Add(movement);

            return Result<StockMutationResultDto>.Success(ReceiveStockCommandHandler.MapResult(item, movement));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock increased. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, MovementType={MovementType}, Quantity={Quantity}, OnHand={OnHand}, Available={Available}",
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.MovementType, request.Quantity,
                result.Value.OnHandQuantity, result.Value.AvailableQuantity);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock increase failed. ProductId={ProductId}, WarehouseId={WarehouseId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.WarehouseId, request.Quantity, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Decrease Stock (StockOut / DamagedStock) ---

public sealed record DecreaseStockCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int Quantity,
    StockMovementType MovementType,
    string Reason,
    string ActorId,
    Guid? ReferenceId = null,
    StockReferenceType ReferenceType = StockReferenceType.None) : InventoryRequest<StockMutationResultDto>;

public sealed class DecreaseStockCommandValidator : AbstractValidator<DecreaseStockCommand>
{
    public DecreaseStockCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.Quantity).GreaterThan(0);
        RuleFor(c => c.MovementType)
            .Must(t => t is StockMovementType.StockOut or StockMovementType.DamagedStock)
            .WithMessage("DecreaseStock only supports StockOut or DamagedStock movement types.");
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
        RuleFor(c => c.ReferenceId).NotEqual(Guid.Empty);
        RuleFor(c => c.ReferenceType).IsInEnum();
    }
}

public sealed class DecreaseStockCommandHandler(
    InventoryCommandExecutor executor,
    IInventoryItemRepository items,
    IStockMovementRepository movements,
    InventoryOptions options,
    TimeProvider timeProvider,
    ILogger<DecreaseStockCommandHandler>? logger = null) : IRequestHandler<DecreaseStockCommand, Result<StockMutationResultDto>>
{
    private readonly ILogger<DecreaseStockCommandHandler> _logger = logger ?? NullLogger<DecreaseStockCommandHandler>.Instance;

    public async Task<Result<StockMutationResultDto>> Handle(DecreaseStockCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var item = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId,
                WarehouseId.From(request.WarehouseId), ct);
            if (item is null)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.InventoryItemNotFound);

            if (request.Quantity > item.AvailableQuantity)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.InsufficientStock);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var movement = item.DecreaseStock(request.Quantity, request.MovementType, StockActor.From(request.ActorId),
                request.Reason, now, request.ReferenceId, request.ReferenceType, options.DefaultLowStockThreshold);
            movements.Add(movement);

            return Result<StockMutationResultDto>.Success(ReceiveStockCommandHandler.MapResult(item, movement));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock decreased. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, MovementType={MovementType}, Quantity={Quantity}, OnHand={OnHand}, Available={Available}",
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.MovementType, request.Quantity,
                result.Value.OnHandQuantity, result.Value.AvailableQuantity);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock decrease failed. ProductId={ProductId}, WarehouseId={WarehouseId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.WarehouseId, request.Quantity, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Adjust Stock ---

public sealed record AdjustStockCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int QuantityDelta,
    string Reason,
    string ActorId,
    Guid? ReferenceId = null) : InventoryRequest<StockMutationResultDto>;

public sealed class AdjustStockCommandValidator : AbstractValidator<AdjustStockCommand>
{
    public AdjustStockCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.QuantityDelta).NotEqual(0).WithMessage("Quantity delta cannot be zero.");
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
        RuleFor(c => c.ReferenceId).NotEqual(Guid.Empty);
    }
}

public sealed class AdjustStockCommandHandler(
    InventoryCommandExecutor executor,
    IInventoryItemRepository items,
    IStockMovementRepository movements,
    InventoryOptions options,
    TimeProvider timeProvider,
    ILogger<AdjustStockCommandHandler>? logger = null) : IRequestHandler<AdjustStockCommand, Result<StockMutationResultDto>>
{
    private readonly ILogger<AdjustStockCommandHandler> _logger = logger ?? NullLogger<AdjustStockCommandHandler>.Instance;

    public async Task<Result<StockMutationResultDto>> Handle(AdjustStockCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var item = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId,
                WarehouseId.From(request.WarehouseId), ct);
            if (item is null)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.InventoryItemNotFound);

            var nextOnHand = (long)item.OnHandQuantity + request.QuantityDelta;
            if (nextOnHand > int.MaxValue)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.StockOverflow);
            if (nextOnHand < item.ReservedQuantity)
                return Result<StockMutationResultDto>.Failure(InventoryErrors.InvalidStockAdjustment);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var movement = item.AdjustStock(request.QuantityDelta, StockActor.From(request.ActorId),
                request.Reason, now, request.ReferenceId, StockReferenceType.ManualAdjustment,
                options.DefaultLowStockThreshold);
            movements.Add(movement);

            return Result<StockMutationResultDto>.Success(ReceiveStockCommandHandler.MapResult(item, movement));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock adjusted. ProductId={ProductId}, ProductVariantId={ProductVariantId}, WarehouseId={WarehouseId}, QuantityDelta={QuantityDelta}, OnHand={OnHand}, Available={Available}",
                request.ProductId, request.ProductVariantId, request.WarehouseId, request.QuantityDelta,
                result.Value.OnHandQuantity, result.Value.AvailableQuantity);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock adjustment failed. ProductId={ProductId}, WarehouseId={WarehouseId}, QuantityDelta={QuantityDelta}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.WarehouseId, request.QuantityDelta, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Set Low Stock Threshold ---

public sealed record SetLowStockThresholdCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int? LowStockThreshold) : InventoryRequest<InventoryItemDto>;

public sealed class SetLowStockThresholdCommandValidator : AbstractValidator<SetLowStockThresholdCommand>
{
    public SetLowStockThresholdCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.WarehouseId).NotEmpty();
        RuleFor(c => c.LowStockThreshold).GreaterThanOrEqualTo(0).When(c => c.LowStockThreshold.HasValue);
    }
}

public sealed class SetLowStockThresholdCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository items,
    TimeProvider timeProvider) : IRequestHandler<SetLowStockThresholdCommand, Result<InventoryItemDto>>
{
    public Task<Result<InventoryItemDto>> Handle(SetLowStockThresholdCommand request, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(async ct =>
        {
            var warehouseId = WarehouseId.From(request.WarehouseId);
            var warehouse = await warehouses.GetByIdAsync(warehouseId, ct);
            if (warehouse is null)
                return Result<InventoryItemDto>.Failure(InventoryErrors.WarehouseNotFound);

            var item = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId, warehouseId, ct);
            if (item is null)
                return Result<InventoryItemDto>.Failure(InventoryErrors.InventoryItemNotFound);

            item.SetLowStockThreshold(request.LowStockThreshold, timeProvider.GetUtcNow().UtcDateTime);

            return Result<InventoryItemDto>.Success(new InventoryItemDto(
                item.Id.Value,
                item.ProductId,
                item.ProductVariantId,
                warehouse.Id.Value,
                warehouse.Code.Value,
                warehouse.Name.Value,
                warehouse.IsActive,
                item.OnHandQuantity,
                item.ReservedQuantity,
                item.AvailableQuantity,
                item.LowStockThreshold,
                item.CreatedAt,
                item.UpdatedAt));
        }, cancellationToken);
}

// --- Transfer Stock Between Warehouses ---

public sealed record TransferStockCommand(
    Guid ProductId,
    Guid? ProductVariantId,
    Guid SourceWarehouseId,
    Guid DestinationWarehouseId,
    int Quantity,
    string Reason,
    string ActorId) : InventoryRequest<StockTransferResultDto>;

public sealed class TransferStockCommandValidator : AbstractValidator<TransferStockCommand>
{
    public TransferStockCommandValidator()
    {
        RuleFor(c => c.ProductId).NotEmpty();
        RuleFor(c => c.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(c => c.SourceWarehouseId).NotEmpty();
        RuleFor(c => c.DestinationWarehouseId).NotEmpty()
            .NotEqual(c => c.SourceWarehouseId).WithMessage("Source and destination warehouses must be different.");
        RuleFor(c => c.Quantity).GreaterThan(0);
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
    }
}

public sealed class TransferStockCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository items,
    IStockMovementRepository movements,
    InventoryOptions options,
    TimeProvider timeProvider,
    ILogger<TransferStockCommandHandler>? logger = null) : IRequestHandler<TransferStockCommand, Result<StockTransferResultDto>>
{
    private readonly ILogger<TransferStockCommandHandler> _logger = logger ?? NullLogger<TransferStockCommandHandler>.Instance;

    public async Task<Result<StockTransferResultDto>> Handle(TransferStockCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var sourceWarehouseId = WarehouseId.From(request.SourceWarehouseId);
            var destWarehouseId = WarehouseId.From(request.DestinationWarehouseId);

            if (sourceWarehouseId == destWarehouseId)
                return Result<StockTransferResultDto>.Failure(InventoryErrors.InvalidStockTransfer);

            var warehouseMap = await warehouses.GetByIdsAsync([sourceWarehouseId, destWarehouseId], ct);
            if (!warehouseMap.ContainsKey(sourceWarehouseId) || !warehouseMap.TryGetValue(destWarehouseId, out var destWarehouse))
                return Result<StockTransferResultDto>.Failure(InventoryErrors.WarehouseNotFound);
            if (!destWarehouse.IsActive)
                return Result<StockTransferResultDto>.Failure(InventoryErrors.WarehouseInactive);

            // Load items in deterministic warehouse ID order to prevent cross-transfer deadlocks.
            var orderedIds = sourceWarehouseId.Value.CompareTo(destWarehouseId.Value) < 0
                ? (First: sourceWarehouseId, Second: destWarehouseId)
                : (First: destWarehouseId, Second: sourceWarehouseId);

            var firstItem = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId, orderedIds.First, ct);
            var secondItem = await items.GetByKeyForUpdateAsync(request.ProductId, request.ProductVariantId, orderedIds.Second, ct);

            var sourceItem = orderedIds.First == sourceWarehouseId ? firstItem : secondItem;
            var destItem = orderedIds.First == destWarehouseId ? firstItem : secondItem;

            if (sourceItem is null)
                return Result<StockTransferResultDto>.Failure(InventoryErrors.InventoryItemNotFound);
            if (request.Quantity > sourceItem.AvailableQuantity)
                return Result<StockTransferResultDto>.Failure(InventoryErrors.InsufficientStock);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            if (destItem is null)
            {
                destItem = InventoryItem.Create(InventoryItemId.New(), request.ProductId, request.ProductVariantId, destWarehouseId, now);
                items.Add(destItem);
            }

            if ((long)destItem.OnHandQuantity + request.Quantity > int.MaxValue)
                return Result<StockTransferResultDto>.Failure(InventoryErrors.StockOverflow);

            var transferId = Guid.NewGuid();
            var transferResult = StockTransfer.Execute(
                sourceItem, destItem, request.Quantity, transferId,
                StockActor.From(request.ActorId), request.Reason, now, options.DefaultLowStockThreshold);

            movements.AddRange([transferResult.OutboundMovement, transferResult.InboundMovement]);

            return Result<StockTransferResultDto>.Success(new StockTransferResultDto(
                transferResult.TransferId,
                request.ProductId,
                request.ProductVariantId,
                sourceWarehouseId.Value,
                destWarehouseId.Value,
                request.Quantity,
                sourceItem.AvailableQuantity,
                destItem.AvailableQuantity,
                transferResult.OutboundMovement.Id.Value,
                transferResult.InboundMovement.Id.Value));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock transferred. TransferId={TransferId}, ProductId={ProductId}, ProductVariantId={ProductVariantId}, SourceWarehouseId={SourceWarehouseId}, DestinationWarehouseId={DestinationWarehouseId}, Quantity={Quantity}",
                result.Value.TransferId, request.ProductId, request.ProductVariantId,
                request.SourceWarehouseId, request.DestinationWarehouseId, request.Quantity);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock transfer failed. ProductId={ProductId}, SourceWarehouseId={SourceWarehouseId}, DestinationWarehouseId={DestinationWarehouseId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.ProductId, request.SourceWarehouseId, request.DestinationWarehouseId, request.Quantity,
                string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
