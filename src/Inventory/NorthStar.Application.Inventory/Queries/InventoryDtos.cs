using NorthStar.Domain.Inventory.Enums;

namespace NorthStar.Application.Inventory.Queries;

public sealed record InventoryPagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, int TotalCount);

public enum InventorySort
{
    UpdatedAt = 0,
    OnHandQuantity = 1,
    AvailableQuantity = 2,
    ReservedQuantity = 3
}

public sealed record WarehouseLocationDto(
    string AddressLine,
    string City,
    string? StateOrProvince,
    string? PostalCode,
    string Country);

public sealed record WarehouseDto(
    Guid Id,
    string Code,
    string Name,
    WarehouseLocationDto Location,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record InventoryItemDto(
    Guid Id,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    bool WarehouseIsActive,
    int OnHandQuantity,
    int ReservedQuantity,
    int AvailableQuantity,
    int? LowStockThreshold,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record ProductInventoryDto(
    Guid ProductId,
    Guid? ProductVariantId,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    IReadOnlyList<InventoryItemDto> WarehouseStocks);

public sealed record VariantAvailabilityDto(
    Guid? ProductVariantId,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    bool IsInStock);

public sealed record ProductAvailabilityDto(
    Guid ProductId,
    int TotalAvailable,
    bool IsInStock,
    IReadOnlyList<VariantAvailabilityDto> Variants);

public sealed record LowStockItemDto(
    Guid Id,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    int OnHandQuantity,
    int ReservedQuantity,
    int AvailableQuantity,
    int EffectiveThreshold);

public sealed record StockMovementDto(
    Guid Id,
    Guid InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    string WarehouseCode,
    StockMovementType MovementType,
    int Quantity,
    int OnHandDelta,
    int ReservedDelta,
    int OnHandAfter,
    int ReservedAfter,
    Guid? ReferenceId,
    StockReferenceType ReferenceType,
    string Reason,
    DateTime OccurredAt,
    string ActorId);

public sealed record ReservationItemDto(
    Guid Id,
    Guid InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    string WarehouseCode,
    int Quantity);

public sealed record ReservationDto(
    Guid Id,
    Guid OrderId,
    ReservationStatus Status,
    string CreatedBy,
    DateTime CreatedAt,
    DateTime ExpiresAt,
    DateTime? ReleasedAt,
    DateTime? FulfilledAt,
    DateTime? ExpiredAt,
    string? ReleaseReason,
    IReadOnlyList<ReservationItemDto> Items);

public sealed record StockMutationResultDto(
    Guid InventoryItemId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid WarehouseId,
    int OnHandQuantity,
    int ReservedQuantity,
    int AvailableQuantity,
    Guid MovementId);

public sealed record StockTransferResultDto(
    Guid TransferId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid SourceWarehouseId,
    Guid DestinationWarehouseId,
    int Quantity,
    int SourceAvailableAfter,
    int DestinationAvailableAfter,
    Guid OutboundMovementId,
    Guid InboundMovementId);

public sealed record ExpireReservationsResultDto(int ExpiredCount);

public sealed record WarehouseSearch(int Page = 1, int PageSize = 20, bool? IsActive = null);

public sealed record InventoryItemSearch(
    int Page = 1,
    int PageSize = 20,
    Guid? ProductId = null,
    Guid? ProductVariantId = null,
    Guid? WarehouseId = null,
    bool? InStockOnly = null,
    InventorySort Sort = InventorySort.UpdatedAt,
    bool Descending = true);

public sealed record StockMovementSearch(
    int Page = 1,
    int PageSize = 20,
    Guid? ProductId = null,
    Guid? ProductVariantId = null,
    Guid? WarehouseId = null,
    StockMovementType? MovementType = null,
    Guid? ReferenceId = null,
    DateTime? FromUtc = null,
    DateTime? ToUtc = null);

public sealed record LowStockSearch(
    int Page = 1,
    int PageSize = 20,
    Guid? WarehouseId = null,
    bool IncludeOutOfStock = true);

public sealed record OutOfStockSearch(
    int Page = 1,
    int PageSize = 20,
    Guid? WarehouseId = null);

public sealed record ActiveReservationSearch(
    int Page = 1,
    int PageSize = 20,
    Guid? OrderId = null,
    Guid? WarehouseId = null);
