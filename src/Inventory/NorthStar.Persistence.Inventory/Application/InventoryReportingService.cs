using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Contracts;
using NorthStar.Application.Inventory;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Persistence.Inventory.Application;

internal sealed class InventoryReportingService(
    InventoryDbContext db,
    ICatalogReportingService catalogReporting,
    InventoryOptions options,
    TimeProvider timeProvider,
    IAuditWriter? auditWriter = null) : IInventoryReportingService, IInventoryReturnService, IInventoryIdempotencyStore, IAuthoritativeStockReader
{
    private readonly IAuditWriter _audit = auditWriter ?? NullAuditWriter.Instance;

    public bool IsAuthoritativeEnabled => options.UseAuthoritativeCatalogAvailability;

    public async Task<IReadOnlyDictionary<AuthoritativeStockKey, AuthoritativeStockEntry>> GetFulfillableStockAsync(
        IReadOnlyCollection<Guid> productIds,
        CancellationToken cancellationToken = default)
    {
        if (productIds.Count == 0)
            return new Dictionary<AuthoritativeStockKey, AuthoritativeStockEntry>();

        var distinct = productIds.Distinct().ToArray();
        var rows = await (
            from item in db.InventoryItems.AsNoTracking()
            join warehouse in db.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive && distinct.Contains(item.ProductId)
            select new
            {
                item.ProductId,
                item.ProductVariantId,
                item.OnHandQuantity,
                item.ReservedQuantity,
                Available = item.OnHandQuantity - item.ReservedQuantity
            }).ToListAsync(cancellationToken);

        return rows
            .GroupBy(r => new AuthoritativeStockKey(r.ProductId, r.ProductVariantId))
            .ToDictionary(
                g => g.Key,
                g => new AuthoritativeStockEntry(
                    TotalOnHand: g.Sum(x => x.OnHandQuantity),
                    TotalReserved: g.Sum(x => x.ReservedQuantity),
                    TotalAvailable: g.Sum(x => x.Available),
                    FulfillableAvailable: g.Max(x => x.Available)));
    }

    public async Task<InventoryAlertsSummaryDto> GetAlertsSummaryAsync(
        Guid? warehouseId = null,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var sellable = await catalogReporting.GetSellableSkusAsync(cancellationToken);

        var warehouseFilter = warehouseId.HasValue ? WarehouseId.From(warehouseId.Value) : (WarehouseId?)null;
        var rawInventoryRows = await (
            from item in db.InventoryItems.AsNoTracking()
            join wh in db.Warehouses.AsNoTracking() on item.WarehouseId equals wh.Id
            where wh.IsActive && (!warehouseFilter.HasValue || wh.Id == warehouseFilter.Value)
            select new
            {
                item.ProductId,
                item.ProductVariantId,
                WarehouseId = wh.Id,
                WarehouseCode = wh.Code,
                WarehouseName = wh.Name,
                item.OnHandQuantity,
                item.ReservedQuantity,
                Available = item.OnHandQuantity - item.ReservedQuantity,
                item.LowStockThreshold
            }).ToListAsync(cancellationToken);

        var inventoryRows = rawInventoryRows.Select(r => new
        {
            r.ProductId,
            r.ProductVariantId,
            WarehouseId = r.WarehouseId.Value,
            WarehouseCode = r.WarehouseCode.Value,
            WarehouseName = r.WarehouseName.Value,
            r.OnHandQuantity,
            r.ReservedQuantity,
            r.Available,
            r.LowStockThreshold
        }).ToList();

        var bySku = inventoryRows.GroupBy(r => (r.ProductId, r.ProductVariantId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var outOfStock = new List<SkuStockAlertDto>();
        var lowStock = new List<SkuStockAlertDto>();
        var unmapped = new List<SkuStockAlertDto>();

        foreach (var sku in sellable)
        {
            if (!bySku.TryGetValue((sku.ProductId, sku.ProductVariantId), out var slices) || slices.Count == 0)
            {
                if (!warehouseId.HasValue)
                {
                    unmapped.Add(new SkuStockAlertDto(
                        sku.ProductId, sku.ProductVariantId, sku.ProductName, sku.Sku, sku.VariantLabel,
                        0, 0, 0, 0, options.DefaultLowStockThreshold, "Unmapped", []));
                }
                continue;
            }

            var whDtos = slices.Select(s =>
            {
                var eff = s.LowStockThreshold ?? options.DefaultLowStockThreshold;
                return new WarehouseStockSliceDto(
                    s.WarehouseId, s.WarehouseCode, s.WarehouseName,
                    s.OnHandQuantity, s.ReservedQuantity, s.Available, eff,
                    IsLowStock: s.Available > 0 && s.Available <= eff,
                    IsOutOfStock: s.Available == 0);
            }).ToArray();

            var totalOnHand = whDtos.Sum(w => w.OnHand);
            var totalReserved = whDtos.Sum(w => w.Reserved);
            var totalAvailable = whDtos.Sum(w => w.Available);
            var maxSingle = whDtos.Max(w => w.Available);
            var minThreshold = whDtos.Min(w => w.EffectiveThreshold);

            if (maxSingle == 0)
            {
                outOfStock.Add(new SkuStockAlertDto(
                    sku.ProductId, sku.ProductVariantId, sku.ProductName, sku.Sku, sku.VariantLabel,
                    totalOnHand, totalReserved, totalAvailable, 0, minThreshold, "OutOfStock", whDtos));
            }
            else if (whDtos.All(w => w.Available <= w.EffectiveThreshold))
            {
                lowStock.Add(new SkuStockAlertDto(
                    sku.ProductId, sku.ProductVariantId, sku.ProductName, sku.Sku, sku.VariantLabel,
                    totalOnHand, totalReserved, totalAvailable, maxSingle, minThreshold, "LowStock", whDtos));
            }
        }

        var nowUtc = now.UtcDateTime;
        var expiredActiveReservations = await db.StockReservations.AsNoTracking()
            .CountAsync(r => r.Status == ReservationStatus.Active && r.ExpiresAt <= nowUtc, cancellationToken);

        return new InventoryAlertsSummaryDto(
            now,
            options.DefaultLowStockThreshold,
            outOfStock.Count,
            lowStock.Count,
            unmapped.Count,
            expiredActiveReservations,
            outOfStock,
            lowStock,
            unmapped);
    }

    public async Task<InventoryReconciliationPreviewDto> PreviewReconciliationAsync(
        Guid? targetWarehouseId = null,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var sellable = await catalogReporting.GetSellableSkusAsync(cancellationToken);

        var rawWarehouses = await db.Warehouses.AsNoTracking()
            .Where(w => w.IsActive)
            .Select(w => new { w.Id, w.Code })
            .ToListAsync(cancellationToken);

        var activeWarehouses = rawWarehouses
            .Select(w => new { Id = w.Id.Value, Code = w.Code.Value })
            .OrderBy(w => w.Code, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var targetWh = targetWarehouseId.HasValue
            ? activeWarehouses.FirstOrDefault(w => w.Id == targetWarehouseId.Value)
            : activeWarehouses.FirstOrDefault();

        var existingRows = await (
            from item in db.InventoryItems.AsNoTracking()
            join wh in db.Warehouses.AsNoTracking() on item.WarehouseId equals wh.Id
            where wh.IsActive
            select new
            {
                item.ProductId,
                item.ProductVariantId,
                item.OnHandQuantity,
                item.ReservedQuantity,
                Available = item.OnHandQuantity - item.ReservedQuantity
            }).ToListAsync(cancellationToken);

        var grouped = existingRows
            .GroupBy(r => (r.ProductId, r.ProductVariantId))
            .ToDictionary(g => g.Key, g => new
            {
                OnHand = g.Sum(x => x.OnHandQuantity),
                Reserved = g.Sum(x => x.ReservedQuantity),
                Available = g.Sum(x => x.Available)
            });

        var rows = new List<InventoryReconciliationRowDto>(sellable.Count);
        var unmappedCount = 0;
        var discrepancyCount = 0;

        foreach (var sku in sellable)
        {
            var mapped = grouped.TryGetValue((sku.ProductId, sku.ProductVariantId), out var inv);
            var onHand = inv?.OnHand ?? 0;
            var reserved = inv?.Reserved ?? 0;
            var available = inv?.Available ?? 0;
            var proposedDelta = Math.Max(0, sku.LegacyCatalogStockQuantity - available);

            string status;
            if (!mapped)
            {
                status = "Unmapped";
                unmappedCount++;
                if (sku.LegacyCatalogStockQuantity > 0) discrepancyCount++;
            }
            else if (available != sku.LegacyCatalogStockQuantity)
            {
                status = "Discrepancy";
                discrepancyCount++;
            }
            else
            {
                status = "Aligned";
            }

            rows.Add(new InventoryReconciliationRowDto(
                sku.ProductId, sku.ProductVariantId, sku.ProductName, sku.Sku, sku.VariantLabel,
                sku.LegacyCatalogStockQuantity, onHand, reserved, available, proposedDelta, status));
        }

        return new InventoryReconciliationPreviewDto(
            now, targetWh?.Id, targetWh?.Code, sellable.Count, unmappedCount, discrepancyCount, rows);
    }

    public async Task<Result<InventoryReconciliationApplyResultDto>> ApplyReconciliationAsync(
        Guid batchId,
        Guid targetWarehouseId,
        string actorId,
        string? actorDisplayName,
        string? staffSessionId,
        CancellationToken cancellationToken = default)
    {
        if (batchId == Guid.Empty)
            return Result<InventoryReconciliationApplyResultDto>.Failure(new Error("inventory.validation", "BatchId is required.", ErrorKind.Validation, "BatchId"));

        var warehouse = await db.Warehouses.SingleOrDefaultAsync(w => w.Id == WarehouseId.From(targetWarehouseId) && w.IsActive, cancellationToken);
        if (warehouse is null)
            return Result<InventoryReconciliationApplyResultDto>.Failure(new Error("inventory.warehouse_not_found", "Active target warehouse was not found.", ErrorKind.NotFound, "TargetWarehouseId"));

        var preview = await PreviewReconciliationAsync(targetWarehouseId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var utcNow = now.UtcDateTime;
        var applied = 0;
        var skipped = 0;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

        foreach (var row in preview.Rows)
        {
            var rowRef = CreateDeterministicRowRef(batchId, row.ProductId, row.ProductVariantId);
            var alreadyDone = await db.StockMovements.AsNoTracking()
                .AnyAsync(m => m.ReferenceId == rowRef && m.ReferenceType == StockReferenceType.ManualAdjustment, cancellationToken);
            if (alreadyDone)
            {
                skipped++;
                continue;
            }
            if (row.ProposedOpeningAdjustment <= 0 && row.Status != "Unmapped")
                continue;

            var item = await db.InventoryItems.SingleOrDefaultAsync(
                i => i.ProductId == row.ProductId && i.ProductVariantId == row.ProductVariantId && i.WarehouseId == warehouse.Id,
                cancellationToken);

            var qty = row.ProposedOpeningAdjustment;
            if (item is null)
            {
                item = InventoryItem.Create(InventoryItemId.New(), row.ProductId, row.ProductVariantId, warehouse.Id, utcNow, null);
                db.InventoryItems.Add(item);
            }

            if (qty > 0)
            {
                var movement = item.ReceiveStock(
                    qty,
                    StockActor.From(actorId),
                    $"Catalog-to-Inventory reconciliation batch {batchId:D}",
                    utcNow,
                    rowRef,
                    StockReferenceType.ManualAdjustment);
                db.StockMovements.Add(movement);
                applied++;
            }
            else
            {
                applied++;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        await _audit.WriteAsync(new AuditEntry(
            Action: "inventory.reconciliation_applied",
            EntityType: "Warehouse",
            EntityId: targetWarehouseId.ToString("D"),
            Result: "Succeeded",
            ActorId: actorId,
            ActorDisplayName: actorDisplayName,
            StaffSessionId: staffSessionId,
            OperationId: batchId.ToString("D"),
            AfterValues: new Dictionary<string, object?>
            {
                ["appliedCount"] = applied,
                ["skippedAlreadyAppliedCount"] = skipped
            }), cancellationToken);

        return Result<InventoryReconciliationApplyResultDto>.Success(
            new InventoryReconciliationApplyResultDto(batchId, targetWarehouseId, applied, skipped, now));
    }

    public async Task<InventoryReportingSummaryDto> GetReportingSummaryAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var alerts = await GetAlertsSummaryAsync(null, cancellationToken);

        var activeWarehouseCount = await db.Warehouses.AsNoTracking().CountAsync(w => w.IsActive, cancellationToken);
        var activeItems = await (
            from item in db.InventoryItems.AsNoTracking()
            join wh in db.Warehouses.AsNoTracking() on item.WarehouseId equals wh.Id
            where wh.IsActive
            select new { item.OnHandQuantity, item.ReservedQuantity })
            .ToListAsync(cancellationToken);

        var totalOnHand = activeItems.Sum(i => i.OnHandQuantity);
        var totalReserved = activeItems.Sum(i => i.ReservedQuantity);
        var totalAvailable = totalOnHand - totalReserved;

        var activeReservations = await db.StockReservations.AsNoTracking()
            .CountAsync(r => r.Status == ReservationStatus.Active, cancellationToken);

        var fromDt = fromUtc.UtcDateTime;
        var toDt = toUtc.UtcDateTime;
        var movements = await db.StockMovements.AsNoTracking()
            .Where(m => m.OccurredAt >= fromDt && m.OccurredAt < toDt)
            .GroupBy(m => m.MovementType)
            .Select(g => new
            {
                MovementType = g.Key,
                Count = g.Count(),
                TotalQuantity = g.Sum(x => x.Quantity),
                NetOnHandDelta = g.Sum(x => x.OnHandDelta)
            })
            .ToListAsync(cancellationToken);

        var movementSummary = movements
            .Select(m => new InventoryMovementPeriodSummaryDto(m.MovementType.ToString(), m.Count, m.TotalQuantity, m.NetOnHandDelta))
            .OrderByDescending(m => m.MovementCount)
            .ToArray();

        return new InventoryReportingSummaryDto(
            now,
            activeWarehouseCount,
            activeItems.Count,
            totalOnHand,
            totalReserved,
            totalAvailable,
            alerts.OutOfStockSkuCount,
            alerts.LowStockSkuCount,
            alerts.UnmappedSkuCount,
            activeReservations,
            alerts.ExpiredActiveReservationCount,
            movementSummary);
    }

    public async Task<Result<RestockReturnLineResult>> RestockReturnedLineAsync(
        RestockReturnLineRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ReturnOperationId == Guid.Empty)
            return Result<RestockReturnLineResult>.Failure(new Error("inventory.validation", "ReturnOperationId is required.", ErrorKind.Validation));
        if (request.SellableQuantity <= 0)
            return Result<RestockReturnLineResult>.Failure(new Error("inventory.validation", "SellableQuantity must be greater than zero.", ErrorKind.Validation));

        var warehouseId = WarehouseId.From(request.DestinationWarehouseId);
        var warehouse = await db.Warehouses.AsNoTracking()
            .SingleOrDefaultAsync(w => w.Id == warehouseId && w.IsActive, cancellationToken);
        if (warehouse is null)
            return Result<RestockReturnLineResult>.Failure(new Error("inventory.warehouse_not_found", "Active receiving warehouse was not found.", ErrorKind.NotFound));

        var utcNow = timeProvider.GetUtcNow().UtcDateTime;
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, cancellationToken);

        // Idempotency guard inside serializable transaction: never double-restock the same ReturnOperationId!
        var existingMovement = await db.StockMovements.AsNoTracking()
            .SingleOrDefaultAsync(
                m => m.ReferenceId == request.ReturnOperationId &&
                     m.ReferenceType == StockReferenceType.CustomerReturn &&
                     m.ProductId == request.ProductId &&
                     m.ProductVariantId == request.ProductVariantId,
                cancellationToken);

        if (existingMovement is not null)
        {
            await tx.CommitAsync(cancellationToken);
            return Result<RestockReturnLineResult>.Success(new RestockReturnLineResult(
                AlreadyApplied: true,
                MovementId: existingMovement.Id.Value,
                OnHandAfter: existingMovement.OnHandAfter,
                AvailableAfter: existingMovement.OnHandAfter - existingMovement.ReservedAfter));
        }

        var item = await db.InventoryItems.SingleOrDefaultAsync(
            i => i.ProductId == request.ProductId &&
                 i.ProductVariantId == request.ProductVariantId &&
                 i.WarehouseId == warehouseId,
            cancellationToken);

        if (item is null)
        {
            item = InventoryItem.Create(InventoryItemId.New(), request.ProductId, request.ProductVariantId, warehouseId, utcNow, null);
            db.InventoryItems.Add(item);
        }

        var movement = item.IncreaseStock(
            request.SellableQuantity,
            StockMovementType.Return,
            StockActor.From(request.ActorId),
            request.Reason,
            utcNow,
            request.ReturnOperationId,
            StockReferenceType.CustomerReturn);

        db.StockMovements.Add(movement);
        await db.SaveChangesAsync(cancellationToken);
        await tx.CommitAsync(cancellationToken);

        await _audit.WriteAsync(new AuditEntry(
            Action: "inventory.return_restocked",
            EntityType: "InventoryItem",
            EntityId: item.Id.Value.ToString("D"),
            Result: "Succeeded",
            ActorId: request.ActorId,
            Reason: request.Reason,
            OperationId: request.ReturnOperationId.ToString("D"),
            AfterValues: new Dictionary<string, object?>
            {
                ["orderId"] = request.OrderId.ToString("D"),
                ["warehouseId"] = request.DestinationWarehouseId.ToString("D"),
                ["quantity"] = request.SellableQuantity,
                ["onHandAfter"] = item.OnHandQuantity,
                ["availableAfter"] = item.AvailableQuantity
            }), cancellationToken);

        return Result<RestockReturnLineResult>.Success(new RestockReturnLineResult(
            AlreadyApplied: false,
            MovementId: movement.Id.Value,
            OnHandAfter: item.OnHandQuantity,
            AvailableAfter: item.AvailableQuantity));
    }

    public async Task<string?> TryGetCompletedPayloadAsync(string scope, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return null;
        return await db.StockIdempotencyRecords.AsNoTracking()
            .Where(r => r.OperationScope == scope && r.IdempotencyKey == idempotencyKey.Trim())
            .Select(r => r.ResponseJson)
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task RecordCompletedAsync(string scope, string idempotencyKey, string responseJson, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return;
        db.StockIdempotencyRecords.Add(new StockIdempotencyRecord
        {
            Id = Guid.CreateVersion7(),
            OperationScope = scope,
            IdempotencyKey = idempotencyKey.Trim(),
            ResponseJson = responseJson,
            CreatedAtUtc = timeProvider.GetUtcNow()
        });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
        }
    }

    private static Guid CreateDeterministicRowRef(Guid batchId, Guid productId, Guid? variantId)
    {
        Span<byte> input = stackalloc byte[48];
        batchId.TryWriteBytes(input[..16]);
        productId.TryWriteBytes(input[16..32]);
        (variantId ?? Guid.Empty).TryWriteBytes(input[32..48]);
        var hash = System.Security.Cryptography.SHA256.HashData(input);
        return new Guid(hash.AsSpan(0, 16));
    }
}
