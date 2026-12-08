namespace NorthStar.Application.Admin.System;

public sealed record ModuleHealthStatusDto(
    string Module,
    string Status, // Healthy | Degraded | Unavailable
    string Summary);

public sealed record AdminSystemReadinessDto(
    DateTimeOffset CheckedAtUtc,
    string OverallStatus,
    string StoreCurrency,
    string StoreTimeZoneId,
    bool AuthoritativeInventoryAvailabilityEnabled,
    DateTime? LastPaymentReconciliationAtUtc,
    string PaymentReconciliationStatus,
    int OpenPaymentExceptions,
    int UnmappedInventorySkus,
    int PendingOrderFollowUps,
    IReadOnlyList<ModuleHealthStatusDto> Modules);

public interface IAdminSystemReadinessService
{
    Task<AdminSystemReadinessDto> CheckAsync(CancellationToken cancellationToken = default);
}
