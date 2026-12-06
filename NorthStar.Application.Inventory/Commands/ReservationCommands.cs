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

// --- Reserve Stock (Multi-Line Atomic Order Reservation) ---

public sealed record ReserveStockLineCommand(Guid ProductId, Guid? ProductVariantId, int Quantity, Guid? WarehouseId = null);

public sealed record ReserveStockCommand(
    Guid OrderId,
    IReadOnlyList<ReserveStockLineCommand> Items,
    string ActorId,
    TimeSpan? TimeToLive = null) : InventoryRequest<ReservationDto>;

public sealed class ReserveStockCommandValidator : AbstractValidator<ReserveStockCommand>
{
    public ReserveStockCommandValidator()
    {
        RuleFor(c => c.OrderId).NotEmpty();
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
        RuleFor(c => c.TimeToLive)
            .Must(ttl => ttl!.Value > TimeSpan.Zero && ttl.Value <= TimeSpan.FromHours(24))
            .When(c => c.TimeToLive.HasValue)
            .WithMessage("Reservation TTL must be greater than zero and at most 24 hours.");
        RuleFor(c => c.Items)
            .NotEmpty().WithMessage("At least one item is required to reserve stock.")
            .Must(lines => lines is null || lines.Count <= 100).WithMessage("A single reservation cannot exceed 100 line items.");
        RuleForEach(c => c.Items).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.ProductVariantId).NotEqual(Guid.Empty);
            line.RuleFor(l => l.WarehouseId).NotEqual(Guid.Empty);
            line.RuleFor(l => l.Quantity).GreaterThan(0);
        });
        RuleFor(c => c.Items)
            .Must(lines => lines is null || lines.Select(l => (l.ProductId, l.ProductVariantId, l.WarehouseId)).Distinct().Count() == lines.Count)
            .WithMessage("Duplicate product/variant/warehouse lines are not allowed in the same reservation request.");
    }
}

public sealed class ReserveStockCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository inventoryItems,
    IStockReservationRepository reservations,
    IStockMovementRepository movements,
    InventoryOptions options,
    TimeProvider timeProvider,
    ILogger<ReserveStockCommandHandler>? logger = null) : IRequestHandler<ReserveStockCommand, Result<ReservationDto>>
{
    private readonly ILogger<ReserveStockCommandHandler> _logger = logger ?? NullLogger<ReserveStockCommandHandler>.Instance;

    public async Task<Result<ReservationDto>> Handle(ReserveStockCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            if (await reservations.HasActiveOrFulfilledForOrderAsync(request.OrderId, ct))
                return Result<ReservationDto>.Failure(InventoryErrors.DuplicateReservation);

            // Pre-validate all explicitly requested warehouses.
            var explicitWarehouseIds = request.Items
                .Where(l => l.WarehouseId.HasValue)
                .Select(l => WarehouseId.From(l.WarehouseId!.Value))
                .Distinct()
                .ToArray();

            var loadedWarehouses = explicitWarehouseIds.Length > 0
                ? await warehouses.GetByIdsAsync(explicitWarehouseIds, ct)
                : new Dictionary<WarehouseId, Warehouse>();

            foreach (var warehouseId in explicitWarehouseIds)
            {
                if (!loadedWarehouses.TryGetValue(warehouseId, out var warehouse))
                    return Result<ReservationDto>.Failure(InventoryErrors.WarehouseNotFound);
                if (!warehouse.IsActive)
                    return Result<ReservationDto>.Failure(InventoryErrors.WarehouseInactive);
            }

            // Resolve every line item deterministically.
            var resolved = new List<(InventoryItem Item, int Quantity)>(request.Items.Count);
            var seenItemIds = new HashSet<InventoryItemId>();

            foreach (var line in request.Items
                         .OrderBy(l => l.ProductId)
                         .ThenBy(l => l.ProductVariantId ?? Guid.Empty)
                         .ThenBy(l => l.WarehouseId ?? Guid.Empty))
            {
                InventoryItem? stockItem;
                if (line.WarehouseId.HasValue)
                {
                    stockItem = await inventoryItems.GetByKeyForUpdateAsync(
                        line.ProductId, line.ProductVariantId, WarehouseId.From(line.WarehouseId.Value), ct);
                }
                else
                {
                    stockItem = await inventoryItems.FindBestAvailableForUpdateAsync(
                        line.ProductId, line.ProductVariantId, line.Quantity, ct);
                }

                if (stockItem is null || stockItem.AvailableQuantity < line.Quantity)
                    return Result<ReservationDto>.Failure(InventoryErrors.InsufficientStock);

                if (!seenItemIds.Add(stockItem.Id))
                    return Result<ReservationDto>.Failure(InventoryErrors.InsufficientStock);

                resolved.Add((stockItem, line.Quantity));
            }

            // Apply mutations in ascending InventoryItemId order for deterministic lock ordering.
            resolved.Sort((a, b) => a.Item.Id.Value.CompareTo(b.Item.Id.Value));

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var ttl = request.TimeToLive ?? TimeSpan.FromMinutes(options.DefaultReservationTtlMinutes);
            var expiresAt = now.Add(ttl);
            var actor = StockActor.From(request.ActorId);
            var reservationId = StockReservationId.New();

            var allocations = resolved.Select(entry => new StockReservationAllocation(
                entry.Item.Id,
                entry.Item.ProductId,
                entry.Item.ProductVariantId,
                entry.Item.WarehouseId,
                entry.Quantity)).ToArray();

            var reservation = StockReservation.Create(reservationId, request.OrderId, allocations, actor, now, expiresAt);

            var createdMovements = new List<StockMovement>(resolved.Count);
            foreach (var (item, quantity) in resolved)
            {
                var movement = item.Reserve(quantity, reservationId, request.OrderId, actor, now, options.DefaultLowStockThreshold);
                createdMovements.Add(movement);
            }

            reservations.Add(reservation);
            movements.AddRange(createdMovements);

            var allWarehouseIds = reservation.Items.Select(i => i.WarehouseId).Distinct().ToArray();
            var warehouseMap = await warehouses.GetByIdsAsync(allWarehouseIds, ct);

            return Result<ReservationDto>.Success(MapDto(reservation, warehouseMap));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Inventory stock reserved. ReservationId={ReservationId}, OrderId={OrderId}, LineCount={LineCount}, ExpiresAtUtc={ExpiresAtUtc:O}",
                result.Value.Id, request.OrderId, result.Value.Items.Count, result.Value.ExpiresAt);
        }
        else
        {
            _logger.LogWarning(
                "Inventory stock reservation failed. OrderId={OrderId}, LineCount={LineCount}, ErrorCodes={ErrorCodes}",
                request.OrderId, request.Items.Count, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }

    internal static ReservationDto MapDto(StockReservation reservation, IReadOnlyDictionary<WarehouseId, Warehouse> warehouseMap) => new(
        reservation.Id.Value,
        reservation.OrderId,
        reservation.Status,
        reservation.CreatedBy.Value,
        reservation.CreatedAt,
        reservation.ExpiresAt,
        reservation.ReleasedAt,
        reservation.FulfilledAt,
        reservation.ExpiredAt,
        reservation.ReleaseReason,
        reservation.Items.Select(item => new ReservationItemDto(
            item.Id.Value,
            item.InventoryItemId.Value,
            item.ProductId,
            item.ProductVariantId,
            item.WarehouseId.Value,
            warehouseMap.TryGetValue(item.WarehouseId, out var wh) ? wh.Code.Value : string.Empty,
            item.Quantity)).ToArray());

    internal static Error MapNonActiveStatusError(ReservationStatus status) => status switch
    {
        ReservationStatus.Released => InventoryErrors.ReservationAlreadyReleased,
        ReservationStatus.Fulfilled => InventoryErrors.ReservationAlreadyFulfilled,
        ReservationStatus.Expired => InventoryErrors.ReservationExpired,
        _ => InventoryErrors.ConcurrentModification
    };
}

// --- Release / Cancel Reservation ---

public sealed record ReleaseReservationCommand(
    Guid ReservationId,
    string Reason,
    string ActorId) : InventoryRequest<ReservationDto>;

public sealed class ReleaseReservationCommandValidator : AbstractValidator<ReleaseReservationCommand>
{
    public ReleaseReservationCommandValidator()
    {
        RuleFor(c => c.ReservationId).NotEmpty();
        RuleFor(c => c.Reason).NotEmpty().MaximumLength(500);
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
    }
}

public sealed class ReleaseReservationCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository inventoryItems,
    IStockReservationRepository reservations,
    IStockMovementRepository movements,
    TimeProvider timeProvider,
    ILogger<ReleaseReservationCommandHandler>? logger = null) : IRequestHandler<ReleaseReservationCommand, Result<ReservationDto>>
{
    private readonly ILogger<ReleaseReservationCommandHandler> _logger = logger ?? NullLogger<ReleaseReservationCommandHandler>.Instance;

    public async Task<Result<ReservationDto>> Handle(ReleaseReservationCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var reservation = await reservations.GetForUpdateAsync(StockReservationId.From(request.ReservationId), ct);
            if (reservation is null)
                return Result<ReservationDto>.Failure(InventoryErrors.ReservationNotFound);

            if (reservation.Status != ReservationStatus.Active)
                return Result<ReservationDto>.Failure(ReserveStockCommandHandler.MapNonActiveStatusError(reservation.Status));

            var orderedLines = reservation.Items.OrderBy(i => i.InventoryItemId.Value).ToArray();
            var stockItems = await inventoryItems.GetByIdsForUpdateAsync(
                orderedLines.Select(l => l.InventoryItemId).ToArray(), ct);
            var itemMap = stockItems.ToDictionary(i => i.Id);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var actor = StockActor.From(request.ActorId);

            reservation.Release(request.Reason, now);

            var createdMovements = new List<StockMovement>(orderedLines.Length);
            foreach (var line in orderedLines)
            {
                if (!itemMap.TryGetValue(line.InventoryItemId, out var stockItem))
                    return Result<ReservationDto>.Failure(InventoryErrors.InventoryItemNotFound);

                createdMovements.Add(stockItem.ReleaseReservation(
                    line.Quantity, reservation.Id, reservation.OrderId, actor, request.Reason, now,
                    StockReferenceType.Reservation));
            }

            movements.AddRange(createdMovements);

            var warehouseMap = await warehouses.GetByIdsAsync(
                orderedLines.Select(l => l.WarehouseId).Distinct().ToArray(), ct);

            return Result<ReservationDto>.Success(ReserveStockCommandHandler.MapDto(reservation, warehouseMap));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Inventory reservation released. ReservationId={ReservationId}, OrderId={OrderId}",
                result.Value.Id, result.Value.OrderId);
        }
        else
        {
            _logger.LogWarning("Inventory reservation release failed. ReservationId={ReservationId}, ErrorCodes={ErrorCodes}",
                request.ReservationId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Fulfill Reservation ---

public sealed record FulfillReservationCommand(
    Guid ReservationId,
    string ActorId) : InventoryRequest<ReservationDto>;

public sealed class FulfillReservationCommandValidator : AbstractValidator<FulfillReservationCommand>
{
    public FulfillReservationCommandValidator()
    {
        RuleFor(c => c.ReservationId).NotEmpty();
        RuleFor(c => c.ActorId).NotEmpty().MaximumLength(StockActor.MaxLength);
    }
}

public sealed class FulfillReservationCommandHandler(
    InventoryCommandExecutor executor,
    IWarehouseRepository warehouses,
    IInventoryItemRepository inventoryItems,
    IStockReservationRepository reservations,
    IStockMovementRepository movements,
    TimeProvider timeProvider,
    ILogger<FulfillReservationCommandHandler>? logger = null) : IRequestHandler<FulfillReservationCommand, Result<ReservationDto>>
{
    private readonly ILogger<FulfillReservationCommandHandler> _logger = logger ?? NullLogger<FulfillReservationCommandHandler>.Instance;

    public async Task<Result<ReservationDto>> Handle(FulfillReservationCommand request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(async ct =>
        {
            var reservation = await reservations.GetForUpdateAsync(StockReservationId.From(request.ReservationId), ct);
            if (reservation is null)
                return Result<ReservationDto>.Failure(InventoryErrors.ReservationNotFound);

            if (reservation.Status != ReservationStatus.Active)
                return Result<ReservationDto>.Failure(ReserveStockCommandHandler.MapNonActiveStatusError(reservation.Status));

            var orderedLines = reservation.Items.OrderBy(i => i.InventoryItemId.Value).ToArray();
            var stockItems = await inventoryItems.GetByIdsForUpdateAsync(
                orderedLines.Select(l => l.InventoryItemId).ToArray(), ct);
            var itemMap = stockItems.ToDictionary(i => i.Id);

            var now = timeProvider.GetUtcNow().UtcDateTime;
            var actor = StockActor.From(request.ActorId);

            reservation.Fulfill(now);

            var createdMovements = new List<StockMovement>(orderedLines.Length);
            foreach (var line in orderedLines)
            {
                if (!itemMap.TryGetValue(line.InventoryItemId, out var stockItem))
                    return Result<ReservationDto>.Failure(InventoryErrors.InventoryItemNotFound);

                createdMovements.Add(stockItem.FulfillReservation(
                    line.Quantity, reservation.Id, reservation.OrderId, actor, now));
            }

            movements.AddRange(createdMovements);

            var warehouseMap = await warehouses.GetByIdsAsync(
                orderedLines.Select(l => l.WarehouseId).Distinct().ToArray(), ct);

            return Result<ReservationDto>.Success(ReserveStockCommandHandler.MapDto(reservation, warehouseMap));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Inventory reservation fulfilled. ReservationId={ReservationId}, OrderId={OrderId}",
                result.Value.Id, result.Value.OrderId);
        }
        else
        {
            _logger.LogWarning("Inventory reservation fulfillment failed. ReservationId={ReservationId}, ErrorCodes={ErrorCodes}",
                request.ReservationId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}

// --- Expire Due Reservations (Batch / Background Job) ---

public sealed record ExpireReservationsCommand(int BatchSize = 100) : InventoryRequest<ExpireReservationsResultDto>;

public sealed class ExpireReservationsCommandValidator : AbstractValidator<ExpireReservationsCommand>
{
    public ExpireReservationsCommandValidator() => RuleFor(c => c.BatchSize).InclusiveBetween(1, 500);
}

public sealed class ExpireReservationsCommandHandler(
    InventoryCommandExecutor executor,
    IInventoryItemRepository inventoryItems,
    IStockReservationRepository reservations,
    IStockMovementRepository movements,
    TimeProvider timeProvider) : IRequestHandler<ExpireReservationsCommand, Result<ExpireReservationsResultDto>>
{
    public async Task<Result<ExpireReservationsResultDto>> Handle(ExpireReservationsCommand request, CancellationToken cancellationToken)
    {
        var sweepUtc = timeProvider.GetUtcNow().UtcDateTime;
        var candidateIds = await reservations.GetExpiredActiveIdsAsync(sweepUtc, request.BatchSize, cancellationToken);
        var expiredCount = 0;

        foreach (var reservationId in candidateIds)
        {
            var outcome = await executor.ExecuteAsync(async ct =>
            {
                var reservation = await reservations.GetForUpdateAsync(reservationId, ct);
                var now = timeProvider.GetUtcNow().UtcDateTime;

                // Another thread may have fulfilled, released, or expired it already.
                if (reservation is null || !reservation.IsExpiredAt(now))
                    return Result<bool>.Success(false);

                var orderedLines = reservation.Items.OrderBy(i => i.InventoryItemId.Value).ToArray();
                var stockItems = await inventoryItems.GetByIdsForUpdateAsync(
                    orderedLines.Select(l => l.InventoryItemId).ToArray(), ct);
                var itemMap = stockItems.ToDictionary(i => i.Id);

                reservation.Expire(now);

                var createdMovements = new List<StockMovement>(orderedLines.Length);
                foreach (var line in orderedLines)
                {
                    if (!itemMap.TryGetValue(line.InventoryItemId, out var stockItem))
                        return Result<bool>.Failure(InventoryErrors.InventoryItemNotFound);

                    createdMovements.Add(stockItem.ReleaseReservation(
                        line.Quantity,
                        reservation.Id,
                        reservation.OrderId,
                        StockActor.System,
                        $"Reservation {reservation.Id} expired automatically.",
                        now,
                        StockReferenceType.ReservationExpiration));
                }

                movements.AddRange(createdMovements);
                return Result<bool>.Success(true);
            }, cancellationToken);

            if (outcome.IsSuccess && outcome.Value)
                expiredCount++;
        }

        return Result<ExpireReservationsResultDto>.Success(new ExpireReservationsResultDto(expiredCount));
    }
}
