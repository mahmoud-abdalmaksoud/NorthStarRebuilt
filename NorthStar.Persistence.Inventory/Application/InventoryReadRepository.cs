using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;
using NorthStar.Persistence.Inventory.Configurations;

namespace NorthStar.Persistence.Inventory.Application;

internal sealed class InventoryReadRepository(InventoryDbContext context) : IInventoryReadRepository
{
    public async Task<InventoryPagedResult<WarehouseDto>> GetWarehousesAsync(
        WarehouseSearch search, CancellationToken cancellationToken)
    {
        var query = context.Warehouses.AsNoTracking();
        if (search.IsActive.HasValue)
            query = query.Where(w => w.IsActive == search.IsActive.Value);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(w => w.Code)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(w => new WarehouseDto(
                w.Id.Value,
                w.Code.Value,
                w.Name.Value,
                new WarehouseLocationDto(w.Location.AddressLine, w.Location.City, w.Location.StateOrProvince,
                    w.Location.PostalCode, w.Location.Country),
                w.IsActive,
                w.CreatedAt,
                w.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new(rows, search.Page, search.PageSize, total);
    }

    public Task<WarehouseDto?> GetWarehouseByIdAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        var id = WarehouseId.From(warehouseId);
        return context.Warehouses.AsNoTracking()
            .Where(w => w.Id == id)
            .Select(w => new WarehouseDto(
                w.Id.Value,
                w.Code.Value,
                w.Name.Value,
                new WarehouseLocationDto(w.Location.AddressLine, w.Location.City, w.Location.StateOrProvince,
                    w.Location.PostalCode, w.Location.Country),
                w.IsActive,
                w.CreatedAt,
                w.UpdatedAt))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<InventoryPagedResult<InventoryItemDto>> GetInventoryItemsAsync(
        InventoryItemSearch search, CancellationToken cancellationToken)
    {
        var query =
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            select new { Item = item, Warehouse = warehouse };

        if (search.ProductId.HasValue)
            query = query.Where(x => x.Item.ProductId == search.ProductId.Value);
        if (search.ProductVariantId.HasValue)
            query = query.Where(x => x.Item.ProductVariantId == search.ProductVariantId.Value);
        if (search.WarehouseId.HasValue)
        {
            var whId = WarehouseId.From(search.WarehouseId.Value);
            query = query.Where(x => x.Item.WarehouseId == whId);
        }
        if (search.InStockOnly == true)
            query = query.Where(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty) > 0);
        else if (search.InStockOnly == false)
            query = query.Where(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty) == 0);

        var total = await query.CountAsync(cancellationToken);

        query = (search.Sort, search.Descending) switch
        {
            (InventorySort.OnHandQuantity, true) => query.OrderByDescending(x => x.Item.OnHandQuantity).ThenBy(x => x.Item.Id),
            (InventorySort.OnHandQuantity, false) => query.OrderBy(x => x.Item.OnHandQuantity).ThenBy(x => x.Item.Id),
            (InventorySort.AvailableQuantity, true) => query.OrderByDescending(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty)).ThenBy(x => x.Item.Id),
            (InventorySort.AvailableQuantity, false) => query.OrderBy(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty)).ThenBy(x => x.Item.Id),
            (InventorySort.ReservedQuantity, true) => query.OrderByDescending(x => x.Item.ReservedQuantity).ThenBy(x => x.Item.Id),
            (InventorySort.ReservedQuantity, false) => query.OrderBy(x => x.Item.ReservedQuantity).ThenBy(x => x.Item.Id),
            (_, false) => query.OrderBy(x => x.Item.UpdatedAt ?? x.Item.CreatedAt).ThenBy(x => x.Item.Id),
            _ => query.OrderByDescending(x => x.Item.UpdatedAt ?? x.Item.CreatedAt).ThenBy(x => x.Item.Id)
        };

        var items = await query
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(x => new InventoryItemDto(
                x.Item.Id.Value,
                x.Item.ProductId,
                x.Item.ProductVariantId,
                x.Warehouse.Id.Value,
                x.Warehouse.Code.Value,
                x.Warehouse.Name.Value,
                x.Warehouse.IsActive,
                x.Item.OnHandQuantity,
                x.Item.ReservedQuantity,
                EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty),
                x.Item.LowStockThreshold,
                x.Item.CreatedAt,
                x.Item.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new(items, search.Page, search.PageSize, total);
    }

    public async Task<ProductInventoryDto> GetInventoryByProductAsync(
        Guid productId, Guid? productVariantId, CancellationToken cancellationToken)
    {
        var query =
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where item.ProductId == productId
            select new { Item = item, Warehouse = warehouse };

        if (productVariantId.HasValue)
            query = query.Where(x => x.Item.ProductVariantId == productVariantId.Value);

        var rows = await query
            .OrderBy(x => x.Warehouse.Code)
            .ThenBy(x => x.Item.ProductVariantId)
            .Select(x => new InventoryItemDto(
                x.Item.Id.Value,
                x.Item.ProductId,
                x.Item.ProductVariantId,
                x.Warehouse.Id.Value,
                x.Warehouse.Code.Value,
                x.Warehouse.Name.Value,
                x.Warehouse.IsActive,
                x.Item.OnHandQuantity,
                x.Item.ReservedQuantity,
                EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty),
                x.Item.LowStockThreshold,
                x.Item.CreatedAt,
                x.Item.UpdatedAt))
            .ToListAsync(cancellationToken);

        var totalOnHand = rows.Sum(r => r.OnHandQuantity);
        var totalReserved = rows.Sum(r => r.ReservedQuantity);
        var totalAvailable = rows.Sum(r => r.AvailableQuantity);
        return new(productId, productVariantId, totalOnHand, totalReserved, totalAvailable, rows);
    }

    public Task<InventoryPagedResult<InventoryItemDto>> GetInventoryByWarehouseAsync(
        Guid warehouseId, int page, int pageSize, CancellationToken cancellationToken) =>
        GetInventoryItemsAsync(new InventoryItemSearch(Page: page, PageSize: pageSize, WarehouseId: warehouseId), cancellationToken);

    public async Task<ProductAvailabilityDto> GetProductAvailabilityAsync(
        Guid productId, CancellationToken cancellationToken)
    {
        var grouped = await (
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive && item.ProductId == productId
            group item by item.ProductVariantId into g
            select new
            {
                ProductVariantId = g.Key,
                TotalOnHand = g.Sum(i => i.OnHandQuantity),
                TotalReserved = g.Sum(i => i.ReservedQuantity),
                TotalAvailable = g.Sum(i => EF.Property<int>(i, InventoryItemConfiguration.AvailableQuantityShadowProperty))
            }).ToListAsync(cancellationToken);

        var variants = grouped
            .OrderBy(v => v.ProductVariantId)
            .Select(v => new VariantAvailabilityDto(
                v.ProductVariantId, v.TotalOnHand, v.TotalReserved, v.TotalAvailable, v.TotalAvailable > 0))
            .ToArray();

        var totalAvailable = variants.Sum(v => v.TotalAvailable);
        return new(productId, totalAvailable, totalAvailable > 0, variants);
    }

    public async Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetBatchAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
            return new Dictionary<ProductStockKey, ProductStockAvailability>();

        var distinctIds = productIds.Distinct().ToArray();
        var grouped = await (
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive && distinctIds.Contains(item.ProductId)
            group item by new { item.ProductId, item.ProductVariantId } into g
            select new
            {
                g.Key.ProductId,
                g.Key.ProductVariantId,
                TotalOnHand = g.Sum(i => i.OnHandQuantity),
                TotalReserved = g.Sum(i => i.ReservedQuantity),
                TotalAvailable = g.Sum(i => EF.Property<int>(i, InventoryItemConfiguration.AvailableQuantityShadowProperty)),
                MaxSingleWarehouseAvailable = g.Max(i => EF.Property<int>(i, InventoryItemConfiguration.AvailableQuantityShadowProperty))
            }).ToListAsync(cancellationToken);

        return grouped.ToDictionary(
            row => new ProductStockKey(row.ProductId, row.ProductVariantId),
            row => new ProductStockAvailability(
                row.ProductId, row.ProductVariantId, row.TotalOnHand, row.TotalReserved, row.TotalAvailable, row.TotalAvailable > 0, row.MaxSingleWarehouseAvailable));
    }

    public async Task<InventoryPagedResult<StockMovementDto>> GetStockMovementsAsync(
        StockMovementSearch search, CancellationToken cancellationToken)
    {
        var query =
            from m in context.StockMovements.AsNoTracking()
            join w in context.Warehouses.AsNoTracking() on m.WarehouseId equals w.Id
            select new { Movement = m, WarehouseCode = w.Code };

        if (search.ProductId.HasValue)
            query = query.Where(x => x.Movement.ProductId == search.ProductId.Value);
        if (search.ProductVariantId.HasValue)
            query = query.Where(x => x.Movement.ProductVariantId == search.ProductVariantId.Value);
        if (search.WarehouseId.HasValue)
        {
            var whId = WarehouseId.From(search.WarehouseId.Value);
            query = query.Where(x => x.Movement.WarehouseId == whId);
        }
        if (search.MovementType.HasValue)
            query = query.Where(x => x.Movement.MovementType == search.MovementType.Value);
        if (search.ReferenceId.HasValue)
            query = query.Where(x => x.Movement.ReferenceId == search.ReferenceId.Value);
        if (search.FromUtc.HasValue)
            query = query.Where(x => x.Movement.OccurredAt >= search.FromUtc.Value);
        if (search.ToUtc.HasValue)
            query = query.Where(x => x.Movement.OccurredAt <= search.ToUtc.Value);

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(x => x.Movement.OccurredAt)
            .ThenByDescending(x => x.Movement.Id)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(x => new StockMovementDto(
                x.Movement.Id.Value,
                x.Movement.InventoryItemId.Value,
                x.Movement.ProductId,
                x.Movement.ProductVariantId,
                x.Movement.WarehouseId.Value,
                x.WarehouseCode.Value,
                x.Movement.MovementType,
                x.Movement.Quantity,
                x.Movement.OnHandDelta,
                x.Movement.ReservedDelta,
                x.Movement.OnHandAfter,
                x.Movement.ReservedAfter,
                x.Movement.ReferenceId,
                x.Movement.ReferenceType,
                x.Movement.Reason,
                x.Movement.OccurredAt,
                x.Movement.ActorId.Value))
            .ToListAsync(cancellationToken);

        return new(rows, search.Page, search.PageSize, total);
    }

    public async Task<InventoryPagedResult<LowStockItemDto>> GetLowStockItemsAsync(
        LowStockSearch search, int defaultThreshold, CancellationToken cancellationToken)
    {
        var query =
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive
                  && EF.Property<int>(item, InventoryItemConfiguration.AvailableQuantityShadowProperty) <= (item.LowStockThreshold ?? defaultThreshold)
            select new { Item = item, Warehouse = warehouse };

        if (!search.IncludeOutOfStock)
            query = query.Where(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty) > 0);
        if (search.WarehouseId.HasValue)
        {
            var whId = WarehouseId.From(search.WarehouseId.Value);
            query = query.Where(x => x.Item.WarehouseId == whId);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(x => EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty))
            .ThenBy(x => x.Warehouse.Code)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(x => new LowStockItemDto(
                x.Item.Id.Value,
                x.Item.ProductId,
                x.Item.ProductVariantId,
                x.Warehouse.Id.Value,
                x.Warehouse.Code.Value,
                x.Warehouse.Name.Value,
                x.Item.OnHandQuantity,
                x.Item.ReservedQuantity,
                EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty),
                x.Item.LowStockThreshold ?? defaultThreshold))
            .ToListAsync(cancellationToken);

        return new(rows, search.Page, search.PageSize, total);
    }

    public async Task<InventoryPagedResult<InventoryItemDto>> GetOutOfStockItemsAsync(
        OutOfStockSearch search, CancellationToken cancellationToken)
    {
        var query =
            from item in context.InventoryItems.AsNoTracking()
            join warehouse in context.Warehouses.AsNoTracking() on item.WarehouseId equals warehouse.Id
            where warehouse.IsActive && EF.Property<int>(item, InventoryItemConfiguration.AvailableQuantityShadowProperty) == 0
            select new { Item = item, Warehouse = warehouse };

        if (search.WarehouseId.HasValue)
        {
            var whId = WarehouseId.From(search.WarehouseId.Value);
            query = query.Where(x => x.Item.WarehouseId == whId);
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(x => x.Warehouse.Code)
            .ThenBy(x => x.Item.ProductId)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .Select(x => new InventoryItemDto(
                x.Item.Id.Value,
                x.Item.ProductId,
                x.Item.ProductVariantId,
                x.Warehouse.Id.Value,
                x.Warehouse.Code.Value,
                x.Warehouse.Name.Value,
                x.Warehouse.IsActive,
                x.Item.OnHandQuantity,
                x.Item.ReservedQuantity,
                EF.Property<int>(x.Item, InventoryItemConfiguration.AvailableQuantityShadowProperty),
                x.Item.LowStockThreshold,
                x.Item.CreatedAt,
                x.Item.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new(rows, search.Page, search.PageSize, total);
    }

    public async Task<ReservationDto?> GetReservationByIdAsync(Guid reservationId, CancellationToken cancellationToken)
    {
        var id = StockReservationId.From(reservationId);
        var reservation = await context.StockReservations.AsNoTracking()
            .Include(r => r.Items)
            .SingleOrDefaultAsync(r => r.Id == id, cancellationToken);

        if (reservation is null) return null;
        return (await MapReservationsAsync([reservation], cancellationToken))[0];
    }

    public async Task<IReadOnlyList<ReservationDto>> GetReservationsByOrderAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var reservations = await context.StockReservations.AsNoTracking()
            .Include(r => r.Items)
            .Where(r => r.OrderId == orderId)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        return await MapReservationsAsync(reservations, cancellationToken);
    }

    public async Task<InventoryPagedResult<ReservationDto>> GetActiveReservationsAsync(
        ActiveReservationSearch search, CancellationToken cancellationToken)
    {
        var query = context.StockReservations.AsNoTracking()
            .Where(r => r.Status == ReservationStatus.Active);

        if (search.OrderId.HasValue)
            query = query.Where(r => r.OrderId == search.OrderId.Value);
        if (search.WarehouseId.HasValue)
        {
            var whId = WarehouseId.From(search.WarehouseId.Value);
            query = query.Where(r => r.Items.Any(i => i.WarehouseId == whId));
        }

        var total = await query.CountAsync(cancellationToken);
        var reservations = await query
            .Include(r => r.Items)
            .OrderBy(r => r.ExpiresAt)
            .Skip((search.Page - 1) * search.PageSize)
            .Take(search.PageSize)
            .ToListAsync(cancellationToken);

        var mapped = await MapReservationsAsync(reservations, cancellationToken);
        return new(mapped, search.Page, search.PageSize, total);
    }

    private async Task<IReadOnlyList<ReservationDto>> MapReservationsAsync(
        IReadOnlyList<Domain.Inventory.StockReservation> reservations, CancellationToken cancellationToken)
    {
        if (reservations.Count == 0) return [];

        var warehouseIds = reservations.SelectMany(r => r.Items).Select(i => i.WarehouseId).Distinct().ToArray();
        var warehouseCodes = await context.Warehouses.AsNoTracking()
            .Where(w => warehouseIds.Contains(w.Id))
            .ToDictionaryAsync(w => w.Id, w => w.Code.Value, cancellationToken);

        return reservations.Select(r => new ReservationDto(
            r.Id.Value,
            r.OrderId,
            r.Status,
            r.CreatedBy.Value,
            r.CreatedAt,
            r.ExpiresAt,
            r.ReleasedAt,
            r.FulfilledAt,
            r.ExpiredAt,
            r.ReleaseReason,
            r.Items.OrderBy(i => i.Id.Value).Select(i => new ReservationItemDto(
                i.Id.Value,
                i.InventoryItemId.Value,
                i.ProductId,
                i.ProductVariantId,
                i.WarehouseId.Value,
                warehouseCodes.GetValueOrDefault(i.WarehouseId, string.Empty),
                i.Quantity)).ToArray())).ToArray();
    }
}
