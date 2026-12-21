using Microsoft.EntityFrameworkCore;
using NorthStar.Application.Admin;
using NorthStar.Application.Admin.System;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Infrastructure.Admin.Auditing;

namespace NorthStar.Infrastructure.Admin;

internal sealed class AdminSystemReadinessService(
    AuditDbContext auditDb,
    StoreReportingOptions storeOptions,
    TimeProvider timeProvider,
    IAuthoritativeStockReader stockReader,
    ICatalogReportingService catalogReporting,
    IInventoryReportingService inventoryReporting,
    IOrdersReportingService ordersReporting,
    IPaymentsReportingService paymentsReporting) : IAdminSystemReadinessService
{
    public async Task<AdminSystemReadinessDto> CheckAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var modules = new List<ModuleHealthStatusDto>();
        var unmappedSkus = 0;
        var pendingFollowUps = 0;
        var openPaymentExceptions = 0;
        DateTime? lastReconciled = null;
        var reconciliationStatus = "Unknown";

        // 1. Audit module
        try
        {
            var canConnect = await auditDb.Database.CanConnectAsync(cancellationToken);
            var eventCount = canConnect ? await auditDb.AuditEvents.AsNoTracking().CountAsync(cancellationToken) : 0;
            modules.Add(new ModuleHealthStatusDto("Audit", canConnect ? "Healthy" : "Unavailable",
                canConnect ? $"Connected ({eventCount} durable events recorded)." : "Audit database unreachable."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            modules.Add(new ModuleHealthStatusDto("Audit", "Unavailable", ex.Message));
        }

        // 2. Catalog module
        try
        {
            var metrics = await catalogReporting.GetMetricsAsync(1, cancellationToken);
            modules.Add(new ModuleHealthStatusDto("Catalog", "Healthy",
                $"{metrics.ActiveProducts} active products, {metrics.ActiveCategories} active categories."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            modules.Add(new ModuleHealthStatusDto("Catalog", "Unavailable", ex.Message));
        }

        // 3. Inventory module
        try
        {
            var alerts = await inventoryReporting.GetAlertsSummaryAsync(null, cancellationToken);
            unmappedSkus = alerts.UnmappedSkuCount;
            var status = alerts.UnmappedSkuCount > 0 || alerts.ExpiredActiveReservationCount > 0 ? "Degraded" : "Healthy";
            modules.Add(new ModuleHealthStatusDto("Inventory", status,
                $"{alerts.OutOfStockSkuCount} out-of-stock, {alerts.LowStockSkuCount} low-stock, {alerts.UnmappedSkuCount} unmapped SKUs."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            modules.Add(new ModuleHealthStatusDto("Inventory", "Unavailable", ex.Message));
        }

        // 4. Orders module
        try
        {
            var attn = await ordersReporting.GetAttentionSummaryAsync(1, 1, cancellationToken);
            pendingFollowUps = attn.PendingFollowUpsCount;
            var status = attn.PendingFollowUpsCount > 0 ? "Degraded" : "Healthy";
            modules.Add(new ModuleHealthStatusDto("Orders", status,
                $"{attn.TotalOrders} total orders, {attn.TotalRequiringAttention} requiring attention, {attn.PendingFollowUpsCount} pending follow-ups."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            modules.Add(new ModuleHealthStatusDto("Orders", "Unavailable", ex.Message));
        }

        // 5. Payments module
        try
        {
            var exc = await paymentsReporting.GetPaymentExceptionsAsync(1, cancellationToken);
            openPaymentExceptions = exc.TotalExceptions;
            lastReconciled = exc.LastReconciledAtUtc;
            reconciliationStatus = exc.ReconciliationStatus;
            var status = exc.TotalExceptions > 0 ? "Degraded" : "Healthy";
            modules.Add(new ModuleHealthStatusDto("Payments", status,
                $"{exc.TotalExceptions} open exceptions (status: {exc.ReconciliationStatus})."));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            modules.Add(new ModuleHealthStatusDto("Payments", "Unavailable", ex.Message));
        }

        var overall = modules.Any(m => m.Status == "Unavailable")
            ? "Unavailable"
            : modules.Any(m => m.Status == "Degraded") ? "Degraded" : "Healthy";

        return new AdminSystemReadinessDto(
            now,
            overall,
            storeOptions.Currency,
            storeOptions.TimeZoneId,
            stockReader.IsAuthoritativeEnabled,
            lastReconciled,
            reconciliationStatus,
            openPaymentExceptions,
            unmappedSkus,
            pendingFollowUps,
            modules);
    }
}
