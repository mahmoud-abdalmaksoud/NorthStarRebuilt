using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;
using NorthStar.Persistence.Inventory.Configurations;

namespace NorthStar.Persistence.Inventory.Application;

internal sealed class WarehouseRepository(InventoryDbContext context) : IWarehouseRepository
{
    public Task<Warehouse?> GetByIdAsync(WarehouseId id, CancellationToken cancellationToken) =>
        context.Warehouses.AsNoTracking().SingleOrDefaultAsync(w => w.Id == id, cancellationToken);

    public Task<Warehouse?> GetForUpdateAsync(WarehouseId id, CancellationToken cancellationToken) =>
        context.Warehouses.SingleOrDefaultAsync(w => w.Id == id, cancellationToken);

    public Task<bool> ExistsByCodeAsync(WarehouseCode code, WarehouseId? excludeId, CancellationToken cancellationToken) =>
        excludeId.HasValue
            ? context.Warehouses.AsNoTracking().AnyAsync(w => w.Code == code && w.Id != excludeId.Value, cancellationToken)
            : context.Warehouses.AsNoTracking().AnyAsync(w => w.Code == code, cancellationToken);

    public async Task<IReadOnlyDictionary<WarehouseId, Warehouse>> GetByIdsAsync(
        IReadOnlyCollection<WarehouseId> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return new Dictionary<WarehouseId, Warehouse>();
        return await context.Warehouses.AsNoTracking()
            .Where(w => ids.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, cancellationToken);
    }

    public void Add(Warehouse warehouse) => context.Warehouses.Add(warehouse);
}

internal sealed class InventoryItemRepository(InventoryDbContext context) : IInventoryItemRepository
{
    public Task<InventoryItem?> GetByIdForUpdateAsync(InventoryItemId id, CancellationToken cancellationToken) =>
        context.InventoryItems.SingleOrDefaultAsync(i => i.Id == id, cancellationToken);

    public Task<InventoryItem?> GetByKeyForUpdateAsync(
        Guid productId, Guid? productVariantId, WarehouseId warehouseId, CancellationToken cancellationToken) =>
        productVariantId.HasValue
            ? context.InventoryItems.SingleOrDefaultAsync(
                i => i.ProductId == productId && i.ProductVariantId == productVariantId && i.WarehouseId == warehouseId,
                cancellationToken)
            : context.InventoryItems.SingleOrDefaultAsync(
                i => i.ProductId == productId && i.ProductVariantId == null && i.WarehouseId == warehouseId,
                cancellationToken);

    public async Task<IReadOnlyList<InventoryItem>> GetByIdsForUpdateAsync(
        IReadOnlyCollection<InventoryItemId> ids, CancellationToken cancellationToken)
    {
        if (ids.Count == 0) return [];
        var items = await context.InventoryItems
            .Where(i => ids.Contains(i.Id))
            .ToListAsync(cancellationToken);
        items.Sort((a, b) => a.Id.Value.CompareTo(b.Id.Value));
        return items;
    }

    public Task<InventoryItem?> FindBestAvailableForUpdateAsync(
        Guid productId, Guid? productVariantId, int requiredQuantity, CancellationToken cancellationToken)
    {
        var query =
            from item in context.InventoryItems
            join warehouse in context.Warehouses on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive
                  && item.ProductId == productId
                  && (productVariantId.HasValue
                      ? item.ProductVariantId == productVariantId
                      : item.ProductVariantId == null)
                  && EF.Property<int>(item, InventoryItemConfiguration.AvailableQuantityShadowProperty) >= requiredQuantity
            orderby EF.Property<int>(item, InventoryItemConfiguration.AvailableQuantityShadowProperty) descending, item.WarehouseId ascending
            select item;

        return query.FirstOrDefaultAsync(cancellationToken);
    }

    public void Add(InventoryItem item) => context.InventoryItems.Add(item);
}

internal sealed class StockReservationRepository(InventoryDbContext context) : IStockReservationRepository
{
    public Task<StockReservation?> GetForUpdateAsync(StockReservationId id, CancellationToken cancellationToken) =>
        context.StockReservations
            .Include(r => r.Items)
            .SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

    public Task<bool> HasActiveOrFulfilledForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        context.StockReservations.AsNoTracking()
            .AnyAsync(r => r.OrderId == orderId
                           && (r.Status == ReservationStatus.Active || r.Status == ReservationStatus.Fulfilled),
                cancellationToken);

    public async Task<IReadOnlyList<StockReservationId>> GetExpiredActiveIdsAsync(
        DateTime utcNow, int batchSize, CancellationToken cancellationToken) =>
        await context.StockReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Active && r.ExpiresAt <= utcNow)
            .OrderBy(r => r.ExpiresAt)
            .Take(batchSize)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StockReservationId>> GetActiveReservationIdsByProductAsync(
        Guid productId, Guid? productVariantId, CancellationToken cancellationToken)
    {
        var query = context.StockReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Active);

        query = productVariantId.HasValue
            ? query.Where(r => r.Items.Any(i => i.ProductId == productId && i.ProductVariantId == productVariantId))
            : query.Where(r => r.Items.Any(i => i.ProductId == productId));

        return await query.Select(r => r.Id).ToListAsync(cancellationToken);
    }

    public void Add(StockReservation reservation) => context.StockReservations.Add(reservation);
}

internal sealed class StockMovementRepository(InventoryDbContext context) : IStockMovementRepository
{
    public void Add(StockMovement movement) => context.StockMovements.Add(movement);
    public void AddRange(IEnumerable<StockMovement> movements) => context.StockMovements.AddRange(movements);
}
