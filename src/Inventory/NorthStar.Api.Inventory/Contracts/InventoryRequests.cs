using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory.Enums;

namespace NorthStar.Api.Inventory.Contracts;

public sealed class CreateWarehouseRequest
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required string AddressLine { get; init; }
    public required string City { get; init; }
    public required string Country { get; init; }
    public string? StateOrProvince { get; init; }
    public string? PostalCode { get; init; }
}

public sealed class UpdateWarehouseRequest
{
    public required string Code { get; init; }
    public required string Name { get; init; }
    public required string AddressLine { get; init; }
    public required string City { get; init; }
    public required string Country { get; init; }
    public string? StateOrProvince { get; init; }
    public string? PostalCode { get; init; }
}

public sealed class WarehouseStatusRequest
{
    public required bool IsActive { get; init; }
}

public sealed class ReceiveStockRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid WarehouseId { get; init; }
    public required int Quantity { get; init; }
    public required string Reason { get; init; }
    public Guid? ReferenceId { get; init; }
    public int? LowStockThreshold { get; init; }
}

public sealed class IncreaseStockRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid WarehouseId { get; init; }
    public required int Quantity { get; init; }
    public StockMovementType MovementType { get; init; } = StockMovementType.StockIn;
    public required string Reason { get; init; }
    public Guid? ReferenceId { get; init; }
    public StockReferenceType ReferenceType { get; init; } = StockReferenceType.None;
}

public sealed class DecreaseStockRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid WarehouseId { get; init; }
    public required int Quantity { get; init; }
    public StockMovementType MovementType { get; init; } = StockMovementType.StockOut;
    public required string Reason { get; init; }
    public Guid? ReferenceId { get; init; }
    public StockReferenceType ReferenceType { get; init; } = StockReferenceType.None;
}

public sealed class AdjustStockRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid WarehouseId { get; init; }
    public required int QuantityDelta { get; init; }
    public required string Reason { get; init; }
    public Guid? ReferenceId { get; init; }
}

public sealed class SetLowStockThresholdRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid WarehouseId { get; init; }
    public int? LowStockThreshold { get; init; }
}

public sealed class TransferStockRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required Guid SourceWarehouseId { get; init; }
    public required Guid DestinationWarehouseId { get; init; }
    public required int Quantity { get; init; }
    public required string Reason { get; init; }
}

public sealed class ReserveStockLineRequest
{
    public required Guid ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public required int Quantity { get; init; }
    public Guid? WarehouseId { get; init; }
}

public sealed class CreateReservationRequest
{
    public required Guid OrderId { get; init; }
    public required IReadOnlyList<ReserveStockLineRequest> Items { get; init; }
    public int? TimeToLiveMinutes { get; init; }
}

public sealed class ReleaseReservationRequest
{
    public required string Reason { get; init; }
}

public sealed class InventoryListQueryRequest
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public Guid? ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public Guid? WarehouseId { get; init; }
    public bool? InStockOnly { get; init; }
    public InventorySort Sort { get; init; } = InventorySort.UpdatedAt;
    public bool Descending { get; init; } = true;

    public InventoryItemSearch ToSearch() =>
        new(Page, PageSize, ProductId, ProductVariantId, WarehouseId, InStockOnly, Sort, Descending);
}

public sealed class StockMovementQueryRequest
{
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public Guid? ProductId { get; init; }
    public Guid? ProductVariantId { get; init; }
    public Guid? WarehouseId { get; init; }
    public StockMovementType? MovementType { get; init; }
    public Guid? ReferenceId { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }

    public StockMovementSearch ToSearch(Guid? overrideProductId = null) =>
        new(Page, PageSize, overrideProductId ?? ProductId, ProductVariantId, WarehouseId, MovementType, ReferenceId, FromUtc, ToUtc);
}
