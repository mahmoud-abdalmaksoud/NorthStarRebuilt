using FluentValidation;
using MediatR;
using NorthStar.Application.Inventory.Abstractions;

namespace NorthStar.Application.Inventory.Queries;

// --- Warehouses ---

public sealed record GetWarehouses(WarehouseSearch Search) : InventoryRequest<InventoryPagedResult<WarehouseDto>>;

public sealed class GetWarehousesValidator : AbstractValidator<GetWarehouses>
{
    public GetWarehousesValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetWarehousesHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetWarehouses, Result<InventoryPagedResult<WarehouseDto>>>
{
    public async Task<Result<InventoryPagedResult<WarehouseDto>>> Handle(GetWarehouses request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<WarehouseDto>>.Success(await repository.GetWarehousesAsync(request.Search, cancellationToken));
}

public sealed record GetWarehouseById(Guid WarehouseId) : InventoryRequest<WarehouseDto>;

public sealed class GetWarehouseByIdValidator : AbstractValidator<GetWarehouseById>
{
    public GetWarehouseByIdValidator() => RuleFor(q => q.WarehouseId).NotEmpty();
}

public sealed class GetWarehouseByIdHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetWarehouseById, Result<WarehouseDto>>
{
    public async Task<Result<WarehouseDto>> Handle(GetWarehouseById request, CancellationToken cancellationToken)
    {
        var warehouse = await repository.GetWarehouseByIdAsync(request.WarehouseId, cancellationToken);
        return warehouse is not null
            ? Result<WarehouseDto>.Success(warehouse)
            : Result<WarehouseDto>.Failure(InventoryErrors.WarehouseNotFound);
    }
}

// --- Inventory Items & Availability ---

public sealed record GetInventoryItems(InventoryItemSearch Search) : InventoryRequest<InventoryPagedResult<InventoryItemDto>>;

public sealed class GetInventoryItemsValidator : AbstractValidator<GetInventoryItems>
{
    public GetInventoryItemsValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.ProductId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.WarehouseId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.Sort).IsInEnum();
    }
}

public sealed class GetInventoryItemsHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetInventoryItems, Result<InventoryPagedResult<InventoryItemDto>>>
{
    public async Task<Result<InventoryPagedResult<InventoryItemDto>>> Handle(GetInventoryItems request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<InventoryItemDto>>.Success(await repository.GetInventoryItemsAsync(request.Search, cancellationToken));
}

public sealed record GetInventoryByProduct(Guid ProductId, Guid? ProductVariantId = null) : InventoryRequest<ProductInventoryDto>;

public sealed class GetInventoryByProductValidator : AbstractValidator<GetInventoryByProduct>
{
    public GetInventoryByProductValidator()
    {
        RuleFor(q => q.ProductId).NotEmpty();
        RuleFor(q => q.ProductVariantId).NotEqual(Guid.Empty);
    }
}

public sealed class GetInventoryByProductHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetInventoryByProduct, Result<ProductInventoryDto>>
{
    public async Task<Result<ProductInventoryDto>> Handle(GetInventoryByProduct request, CancellationToken cancellationToken) =>
        Result<ProductInventoryDto>.Success(await repository.GetInventoryByProductAsync(
            request.ProductId, request.ProductVariantId, cancellationToken));
}

public sealed record GetInventoryByWarehouse(Guid WarehouseId, int Page = 1, int PageSize = 20)
    : InventoryRequest<InventoryPagedResult<InventoryItemDto>>;

public sealed class GetInventoryByWarehouseValidator : AbstractValidator<GetInventoryByWarehouse>
{
    public GetInventoryByWarehouseValidator()
    {
        RuleFor(q => q.WarehouseId).NotEmpty();
        RuleFor(q => q.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class GetInventoryByWarehouseHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetInventoryByWarehouse, Result<InventoryPagedResult<InventoryItemDto>>>
{
    public async Task<Result<InventoryPagedResult<InventoryItemDto>>> Handle(GetInventoryByWarehouse request, CancellationToken cancellationToken)
    {
        var warehouse = await repository.GetWarehouseByIdAsync(request.WarehouseId, cancellationToken);
        if (warehouse is null)
            return Result<InventoryPagedResult<InventoryItemDto>>.Failure(InventoryErrors.WarehouseNotFound);

        return Result<InventoryPagedResult<InventoryItemDto>>.Success(
            await repository.GetInventoryByWarehouseAsync(request.WarehouseId, request.Page, request.PageSize, cancellationToken));
    }
}

public sealed record GetAvailableStock(Guid ProductId) : InventoryRequest<ProductAvailabilityDto>;

public sealed class GetAvailableStockValidator : AbstractValidator<GetAvailableStock>
{
    public GetAvailableStockValidator() => RuleFor(q => q.ProductId).NotEmpty();
}

public sealed class GetAvailableStockHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetAvailableStock, Result<ProductAvailabilityDto>>
{
    public async Task<Result<ProductAvailabilityDto>> Handle(GetAvailableStock request, CancellationToken cancellationToken) =>
        Result<ProductAvailabilityDto>.Success(await repository.GetProductAvailabilityAsync(request.ProductId, cancellationToken));
}

// --- Movements, Low Stock & Out of Stock ---

public sealed record GetStockMovements(StockMovementSearch Search) : InventoryRequest<InventoryPagedResult<StockMovementDto>>;

public sealed class GetStockMovementsValidator : AbstractValidator<GetStockMovements>
{
    public GetStockMovementsValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.ProductId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.ProductVariantId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.WarehouseId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.ReferenceId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.MovementType).IsInEnum().When(q => q.Search.MovementType.HasValue);
        RuleFor(q => q.Search.ToUtc)
            .GreaterThanOrEqualTo(q => q.Search.FromUtc!.Value)
            .When(q => q.Search.FromUtc.HasValue && q.Search.ToUtc.HasValue);
    }
}

public sealed class GetStockMovementsHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetStockMovements, Result<InventoryPagedResult<StockMovementDto>>>
{
    public async Task<Result<InventoryPagedResult<StockMovementDto>>> Handle(GetStockMovements request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<StockMovementDto>>.Success(await repository.GetStockMovementsAsync(request.Search, cancellationToken));
}

public sealed record GetLowStockItems(LowStockSearch Search) : InventoryRequest<InventoryPagedResult<LowStockItemDto>>;

public sealed class GetLowStockItemsValidator : AbstractValidator<GetLowStockItems>
{
    public GetLowStockItemsValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.WarehouseId).NotEqual(Guid.Empty);
    }
}

public sealed class GetLowStockItemsHandler(IInventoryReadRepository repository, InventoryOptions options)
    : IRequestHandler<GetLowStockItems, Result<InventoryPagedResult<LowStockItemDto>>>
{
    public async Task<Result<InventoryPagedResult<LowStockItemDto>>> Handle(GetLowStockItems request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<LowStockItemDto>>.Success(
            await repository.GetLowStockItemsAsync(request.Search, options.DefaultLowStockThreshold, cancellationToken));
}

public sealed record GetOutOfStockItems(OutOfStockSearch Search) : InventoryRequest<InventoryPagedResult<InventoryItemDto>>;

public sealed class GetOutOfStockItemsValidator : AbstractValidator<GetOutOfStockItems>
{
    public GetOutOfStockItemsValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.WarehouseId).NotEqual(Guid.Empty);
    }
}

public sealed class GetOutOfStockItemsHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetOutOfStockItems, Result<InventoryPagedResult<InventoryItemDto>>>
{
    public async Task<Result<InventoryPagedResult<InventoryItemDto>>> Handle(GetOutOfStockItems request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<InventoryItemDto>>.Success(await repository.GetOutOfStockItemsAsync(request.Search, cancellationToken));
}

// --- Reservations ---

public sealed record GetReservationById(Guid ReservationId) : InventoryRequest<ReservationDto>;

public sealed class GetReservationByIdValidator : AbstractValidator<GetReservationById>
{
    public GetReservationByIdValidator() => RuleFor(q => q.ReservationId).NotEmpty();
}

public sealed class GetReservationByIdHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetReservationById, Result<ReservationDto>>
{
    public async Task<Result<ReservationDto>> Handle(GetReservationById request, CancellationToken cancellationToken)
    {
        var reservation = await repository.GetReservationByIdAsync(request.ReservationId, cancellationToken);
        return reservation is not null
            ? Result<ReservationDto>.Success(reservation)
            : Result<ReservationDto>.Failure(InventoryErrors.ReservationNotFound);
    }
}

public sealed record GetReservationsByOrder(Guid OrderId) : InventoryRequest<IReadOnlyList<ReservationDto>>;

public sealed class GetReservationsByOrderValidator : AbstractValidator<GetReservationsByOrder>
{
    public GetReservationsByOrderValidator() => RuleFor(q => q.OrderId).NotEmpty();
}

public sealed class GetReservationsByOrderHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetReservationsByOrder, Result<IReadOnlyList<ReservationDto>>>
{
    public async Task<Result<IReadOnlyList<ReservationDto>>> Handle(GetReservationsByOrder request, CancellationToken cancellationToken) =>
        Result<IReadOnlyList<ReservationDto>>.Success(await repository.GetReservationsByOrderAsync(request.OrderId, cancellationToken));
}

public sealed record GetActiveReservations(ActiveReservationSearch Search) : InventoryRequest<InventoryPagedResult<ReservationDto>>;

public sealed class GetActiveReservationsValidator : AbstractValidator<GetActiveReservations>
{
    public GetActiveReservationsValidator()
    {
        RuleFor(q => q.Search.Page).InclusiveBetween(1, int.MaxValue / 100);
        RuleFor(q => q.Search.PageSize).InclusiveBetween(1, 100);
        RuleFor(q => q.Search.OrderId).NotEqual(Guid.Empty);
        RuleFor(q => q.Search.WarehouseId).NotEqual(Guid.Empty);
    }
}

public sealed class GetActiveReservationsHandler(IInventoryReadRepository repository)
    : IRequestHandler<GetActiveReservations, Result<InventoryPagedResult<ReservationDto>>>
{
    public async Task<Result<InventoryPagedResult<ReservationDto>>> Handle(GetActiveReservations request, CancellationToken cancellationToken) =>
        Result<InventoryPagedResult<ReservationDto>>.Success(await repository.GetActiveReservationsAsync(request.Search, cancellationToken));
}
