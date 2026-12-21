using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common;
using NorthStar.Application.Inventory;
using NorthStar.Application.Inventory.Abstractions;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.EventHandlers;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Domain.Inventory.ValueObjects;

namespace NorthStar.Application.Inventory.Tests;

internal sealed class FakeTimeProvider(DateTimeOffset initial) : TimeProvider
{
    private DateTimeOffset _now = initial;
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan delta) => _now = _now.Add(delta);
}

internal sealed class InMemoryInventoryHarness : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));
    public FakeCatalog Catalog { get; } = new();
    public InMemoryStore Store { get; } = new();
    public ISender Sender => _provider.GetRequiredService<ISender>();
    public IInventoryReservationService ReservationService => _provider.GetRequiredService<IInventoryReservationService>();

    public InMemoryInventoryHarness(InventoryOptions? options = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(Clock);
        services.AddSingleton<ILogger<CatalogLifecycleEventHandlers>>(NullLogger<CatalogLifecycleEventHandlers>.Instance);
        services.AddSingleton<ICartProductCatalog>(Catalog);
        services.AddSingleton(Store);
        services.AddSingleton<IWarehouseRepository>(Store);
        services.AddSingleton<IInventoryItemRepository>(Store);
        services.AddSingleton<IStockReservationRepository>(Store);
        services.AddSingleton<IStockMovementRepository>(Store);
        services.AddSingleton<IInventoryUnitOfWork>(Store);
        services.AddSingleton<IInventoryReadRepository>(Store);
        services.AddInventoryApplication(options);
        _provider = services.BuildServiceProvider();
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}

internal sealed class FakeCatalog : ICartProductCatalog
{
    private readonly Dictionary<Guid, CartProduct> _products = [];

    public Guid AddStandaloneProduct(string name = "T-Shirt", bool isActive = true)
    {
        var id = Guid.NewGuid();
        _products[id] = new CartProduct(id, name, null, isActive, [new CartProductOffer(null, 25m, true, null)]);
        return id;
    }

    public (Guid ProductId, Guid VariantId) AddVariantProduct(string name = "Jacket", bool isActive = true)
    {
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        _products[productId] = new CartProduct(productId, name, null, isActive, [new CartProductOffer(variantId, 80m, true, 0)]);
        return (productId, variantId);
    }

    public Task<IReadOnlyDictionary<Guid, CartProduct>> GetProductsAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, CartProduct> result = productIds
            .Where(_products.ContainsKey)
            .Distinct()
            .ToDictionary(id => id, id => _products[id]);
        return Task.FromResult(result);
    }
}

internal sealed class InMemoryStore :
    IWarehouseRepository,
    IInventoryItemRepository,
    IStockReservationRepository,
    IStockMovementRepository,
    IInventoryUnitOfWork,
    IInventoryReadRepository
{
    public List<Warehouse> Warehouses { get; } = [];
    public List<InventoryItem> Items { get; } = [];
    public List<StockReservation> Reservations { get; } = [];
    public List<StockMovement> Movements { get; } = [];

    private readonly List<Warehouse> _pendingWarehouses = [];
    private readonly List<InventoryItem> _pendingItems = [];
    private readonly List<StockReservation> _pendingReservations = [];
    private readonly List<StockMovement> _pendingMovements = [];

    public int RemainingConcurrencyFailures { get; set; }
    public InventoryUniqueConstraintKind? NextUniqueFailure { get; set; }
    public int CommitCount { get; private set; }
    public int RollbackCount { get; private set; }

    public Task BeginAsync(CancellationToken cancellationToken)
    {
        _pendingWarehouses.Clear();
        _pendingItems.Clear();
        _pendingReservations.Clear();
        _pendingMovements.Clear();
        return Task.CompletedTask;
    }

    public Task CommitAsync(CancellationToken cancellationToken)
    {
        if (RemainingConcurrencyFailures > 0)
        {
            RemainingConcurrencyFailures--;
            throw new InventoryConcurrencyConflictException("Simulated concurrency conflict", new InvalidOperationException());
        }

        if (NextUniqueFailure is { } kind)
        {
            NextUniqueFailure = null;
            throw new InventoryUniqueConstraintException(kind, "Simulated unique violation", new InvalidOperationException());
        }

        Warehouses.AddRange(_pendingWarehouses);
        Items.AddRange(_pendingItems);
        Reservations.AddRange(_pendingReservations);
        Movements.AddRange(_pendingMovements);
        _pendingWarehouses.Clear();
        _pendingItems.Clear();
        _pendingReservations.Clear();
        _pendingMovements.Clear();
        CommitCount++;
        return Task.CompletedTask;
    }

    public Task RollbackAsync(CancellationToken cancellationToken)
    {
        _pendingWarehouses.Clear();
        _pendingItems.Clear();
        _pendingReservations.Clear();
        _pendingMovements.Clear();
        RollbackCount++;
        return Task.CompletedTask;
    }

    private IEnumerable<Warehouse> AllWarehouses => Warehouses.Concat(_pendingWarehouses);
    private IEnumerable<InventoryItem> AllItems => Items.Concat(_pendingItems);
    private IEnumerable<StockReservation> AllReservations => Reservations.Concat(_pendingReservations);

    public Task<Warehouse?> GetByIdAsync(WarehouseId id, CancellationToken cancellationToken) =>
        Task.FromResult(AllWarehouses.SingleOrDefault(w => w.Id == id));

    public Task<Warehouse?> GetForUpdateAsync(WarehouseId id, CancellationToken cancellationToken) =>
        GetByIdAsync(id, cancellationToken);

    public Task<bool> ExistsByCodeAsync(WarehouseCode code, WarehouseId? excludeId, CancellationToken cancellationToken) =>
        Task.FromResult(AllWarehouses.Any(w => w.Code == code && w.Id != excludeId));

    public Task<IReadOnlyDictionary<WarehouseId, Warehouse>> GetByIdsAsync(IReadOnlyCollection<WarehouseId> ids, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<WarehouseId, Warehouse> dict = AllWarehouses.Where(w => ids.Contains(w.Id)).ToDictionary(w => w.Id);
        return Task.FromResult(dict);
    }

    public void Add(Warehouse warehouse) => _pendingWarehouses.Add(warehouse);

    public Task<InventoryItem?> GetByIdForUpdateAsync(InventoryItemId id, CancellationToken cancellationToken) =>
        Task.FromResult(AllItems.SingleOrDefault(i => i.Id == id));

    public Task<InventoryItem?> GetByKeyForUpdateAsync(Guid productId, Guid? productVariantId, WarehouseId warehouseId, CancellationToken cancellationToken) =>
        Task.FromResult(AllItems.SingleOrDefault(i => i.ProductId == productId && i.ProductVariantId == productVariantId && i.WarehouseId == warehouseId));

    public Task<IReadOnlyList<InventoryItem>> GetByIdsForUpdateAsync(IReadOnlyCollection<InventoryItemId> ids, CancellationToken cancellationToken)
    {
        IReadOnlyList<InventoryItem> result = AllItems.Where(i => ids.Contains(i.Id)).OrderBy(i => i.Id.Value).ToArray();
        return Task.FromResult(result);
    }

    public Task<InventoryItem?> FindBestAvailableForUpdateAsync(Guid productId, Guid? productVariantId, int requiredQuantity, CancellationToken cancellationToken)
    {
        var activeWarehouseIds = AllWarehouses.Where(w => w.IsActive).Select(w => w.Id).ToHashSet();
        var best = AllItems
            .Where(i => i.ProductId == productId && i.ProductVariantId == productVariantId
                        && activeWarehouseIds.Contains(i.WarehouseId) && i.AvailableQuantity >= requiredQuantity)
            .OrderByDescending(i => i.AvailableQuantity)
            .ThenBy(i => i.WarehouseId.Value)
            .FirstOrDefault();
        return Task.FromResult(best);
    }

    public void Add(InventoryItem item) => _pendingItems.Add(item);

    public Task<StockReservation?> GetForUpdateAsync(StockReservationId id, CancellationToken cancellationToken) =>
        Task.FromResult(AllReservations.SingleOrDefault(r => r.Id == id));

    public Task<bool> HasActiveOrFulfilledForOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult(AllReservations.Any(r => r.OrderId == orderId && r.Status is ReservationStatus.Active or ReservationStatus.Fulfilled));

    public Task<IReadOnlyList<StockReservationId>> GetExpiredActiveIdsAsync(DateTime utcNow, int batchSize, CancellationToken cancellationToken)
    {
        IReadOnlyList<StockReservationId> ids = Reservations
            .Where(r => r.Status == ReservationStatus.Active && r.ExpiresAt <= utcNow)
            .OrderBy(r => r.ExpiresAt)
            .Take(batchSize)
            .Select(r => r.Id)
            .ToArray();
        return Task.FromResult(ids);
    }

    public Task<IReadOnlyList<StockReservationId>> GetActiveReservationIdsByProductAsync(Guid productId, Guid? productVariantId, CancellationToken cancellationToken)
    {
        IReadOnlyList<StockReservationId> ids = Reservations
            .Where(r => r.Status == ReservationStatus.Active && r.Items.Any(i =>
                i.ProductId == productId && (!productVariantId.HasValue || i.ProductVariantId == productVariantId)))
            .Select(r => r.Id)
            .ToArray();
        return Task.FromResult(ids);
    }

    public void Add(StockReservation reservation) => _pendingReservations.Add(reservation);
    public void Add(StockMovement movement) => _pendingMovements.Add(movement);
    public void AddRange(IEnumerable<StockMovement> movements) => _pendingMovements.AddRange(movements);

    // Read repository stubs for query tests
    public Task<InventoryPagedResult<WarehouseDto>> GetWarehousesAsync(WarehouseSearch search, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<WarehouseDto>([], search.Page, search.PageSize, 0));

    public Task<WarehouseDto?> GetWarehouseByIdAsync(Guid warehouseId, CancellationToken cancellationToken)
    {
        var w = Warehouses.SingleOrDefault(x => x.Id.Value == warehouseId);
        return Task.FromResult(w is null ? null : new WarehouseDto(w.Id.Value, w.Code.Value, w.Name.Value,
            new WarehouseLocationDto(w.Location.AddressLine, w.Location.City, w.Location.StateOrProvince, w.Location.PostalCode, w.Location.Country),
            w.IsActive, w.CreatedAt, w.UpdatedAt));
    }

    public Task<InventoryPagedResult<InventoryItemDto>> GetInventoryItemsAsync(InventoryItemSearch search, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<InventoryItemDto>([], search.Page, search.PageSize, 0));

    public Task<ProductInventoryDto> GetInventoryByProductAsync(Guid productId, Guid? productVariantId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProductInventoryDto(productId, productVariantId, 0, 0, 0, []));

    public Task<InventoryPagedResult<InventoryItemDto>> GetInventoryByWarehouseAsync(Guid warehouseId, int page, int pageSize, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<InventoryItemDto>([], page, pageSize, 0));

    public Task<ProductAvailabilityDto> GetProductAvailabilityAsync(Guid productId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProductAvailabilityDto(productId, 0, false, []));

    public Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetBatchAvailabilityAsync(
        IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>>(new Dictionary<ProductStockKey, ProductStockAvailability>());

    public Task<InventoryPagedResult<StockMovementDto>> GetStockMovementsAsync(StockMovementSearch search, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<StockMovementDto>([], search.Page, search.PageSize, 0));

    public Task<InventoryPagedResult<LowStockItemDto>> GetLowStockItemsAsync(LowStockSearch search, int defaultThreshold, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<LowStockItemDto>([], search.Page, search.PageSize, 0));

    public Task<InventoryPagedResult<InventoryItemDto>> GetOutOfStockItemsAsync(OutOfStockSearch search, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<InventoryItemDto>([], search.Page, search.PageSize, 0));

    public Task<ReservationDto?> GetReservationByIdAsync(Guid reservationId, CancellationToken cancellationToken) =>
        Task.FromResult<ReservationDto?>(null);

    public Task<IReadOnlyList<ReservationDto>> GetReservationsByOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ReservationDto>>([]);

    public Task<InventoryPagedResult<ReservationDto>> GetActiveReservationsAsync(ActiveReservationSearch search, CancellationToken cancellationToken) =>
        Task.FromResult(new InventoryPagedResult<ReservationDto>([], search.Page, search.PageSize, 0));
}
