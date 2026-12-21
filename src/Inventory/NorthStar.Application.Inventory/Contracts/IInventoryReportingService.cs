using NorthStar.Application.Common;

namespace NorthStar.Application.Inventory.Contracts;

public sealed record SkuStockAlertDto(
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string Sku,
    string? VariantLabel,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    int MaxSingleWarehouseAvailable,
    int EffectiveThreshold,
    string AlertType,
    IReadOnlyList<WarehouseStockSliceDto> Warehouses);

public sealed record WarehouseStockSliceDto(
    Guid WarehouseId,
    string WarehouseCode,
    string WarehouseName,
    int OnHand,
    int Reserved,
    int Available,
    int EffectiveThreshold,
    bool IsLowStock,
    bool IsOutOfStock);

public sealed record InventoryAlertsSummaryDto(
    DateTimeOffset AsOfUtc,
    int DefaultLowStockThreshold,
    int OutOfStockSkuCount,
    int LowStockSkuCount,
    int UnmappedSkuCount,
    int ExpiredActiveReservationCount,
    IReadOnlyList<SkuStockAlertDto> OutOfStockSkus,
    IReadOnlyList<SkuStockAlertDto> LowStockSkus,
    IReadOnlyList<SkuStockAlertDto> UnmappedSkus);

public sealed record InventoryReconciliationRowDto(
    Guid ProductId,
    Guid? ProductVariantId,
    string ProductName,
    string Sku,
    string? VariantLabel,
    int LegacyCatalogStock,
    int InventoryOnHand,
    int InventoryReserved,
    int InventoryAvailable,
    int ProposedOpeningAdjustment,
    string Status);

public sealed record InventoryReconciliationPreviewDto(
    DateTimeOffset GeneratedAtUtc,
    Guid? DefaultTargetWarehouseId,
    string? DefaultTargetWarehouseCode,
    int TotalSellableOffers,
    int UnmappedCount,
    int DiscrepancyCount,
    IReadOnlyList<InventoryReconciliationRowDto> Rows);

public sealed record InventoryReconciliationApplyResultDto(
    Guid BatchId,
    Guid WarehouseId,
    int AppliedCount,
    int SkippedAlreadyAppliedCount,
    DateTimeOffset AppliedAtUtc);

public sealed record InventoryMovementPeriodSummaryDto(
    string MovementType,
    int MovementCount,
    int TotalQuantity,
    int NetOnHandDelta);

public sealed record InventoryReportingSummaryDto(
    DateTimeOffset AsOfUtc,
    int ActiveWarehouseCount,
    int TrackedInventoryRows,
    int TotalOnHand,
    int TotalReserved,
    int TotalAvailable,
    int OutOfStockSkuCount,
    int LowStockSkuCount,
    int UnmappedSkuCount,
    int ActiveReservationCount,
    int OverdueReservationCount,
    IReadOnlyList<InventoryMovementPeriodSummaryDto> MovementSummary);

public sealed record RestockReturnLineRequest(
    Guid ReturnOperationId,
    Guid OrderId,
    Guid ProductId,
    Guid? ProductVariantId,
    Guid DestinationWarehouseId,
    int SellableQuantity,
    string Reason,
    string ActorId);

public sealed record RestockReturnLineResult(
    bool AlreadyApplied,
    Guid? MovementId,
    int OnHandAfter,
    int AvailableAfter);

public interface IInventoryReportingService
{
    Task<InventoryAlertsSummaryDto> GetAlertsSummaryAsync(Guid? warehouseId = null, CancellationToken cancellationToken = default);
    Task<InventoryReconciliationPreviewDto> PreviewReconciliationAsync(Guid? targetWarehouseId = null, CancellationToken cancellationToken = default);
    Task<Result<InventoryReconciliationApplyResultDto>> ApplyReconciliationAsync(
        Guid batchId,
        Guid targetWarehouseId,
        string actorId,
        string? actorDisplayName,
        string? staffSessionId,
        CancellationToken cancellationToken = default);
    Task<InventoryReportingSummaryDto> GetReportingSummaryAsync(
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        CancellationToken cancellationToken = default);
}

public interface IInventoryReturnService
{
    Task<Result<RestockReturnLineResult>> RestockReturnedLineAsync(
        RestockReturnLineRequest request,
        CancellationToken cancellationToken = default);
}

public interface IInventoryIdempotencyStore
{
    Task<string?> TryGetCompletedPayloadAsync(string scope, string idempotencyKey, CancellationToken cancellationToken = default);
    Task RecordCompletedAsync(string scope, string idempotencyKey, string responseJson, CancellationToken cancellationToken = default);
}
