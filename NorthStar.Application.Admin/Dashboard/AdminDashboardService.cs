using NorthStar.Application.Admin.Reporting;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Payments.Contracts;

namespace NorthStar.Application.Admin.Dashboard;

public sealed record DashboardOperationsDto(
    DateTimeOffset AsOfUtc,
    string StoreCurrency,
    string StoreTimeZoneId,
    OrderAttentionSummaryDto? Orders,
    PaymentExceptionsSummaryDto? PaymentExceptions,
    CatalogMetricsSnapshot? Catalog,
    InventoryAlertsSummaryDto? InventoryAlerts,
    CustomerMetricsSnapshot? Customers,
    IReadOnlyDictionary<string, string> SectionErrors);

public sealed record DashboardAnalyticsDto(
    string Preset,
    string StoreCurrency,
    string StoreTimeZoneId,
    DateOnly FromLocalDate,
    DateOnly ToLocalDate,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    ConfirmedRevenueAnalyticsDto? Revenue,
    OrdersPeriodAnalyticsDto? Orders,
    CatalogMetricsSnapshot? Catalog,
    InventoryReportingSummaryDto? Inventory,
    CustomerMetricsSnapshot? Customers,
    IReadOnlyDictionary<string, string> SectionErrors);

public interface IAdminDashboardService
{
    Task<DashboardOperationsDto> GetOperationsAsync(IReadOnlySet<string> permissions, CancellationToken cancellationToken = default);
    Task<DashboardAnalyticsDto> GetAnalyticsAsync(
        IReadOnlySet<string> permissions,
        string? preset,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken = default);
}

internal sealed class AdminDashboardService(
    StoreReportingOptions storeOptions,
    TimeProvider timeProvider,
    IOrdersReportingService ordersReporting,
    IPaymentsReportingService paymentsReporting,
    ICatalogReportingService catalogReporting,
    IInventoryReportingService inventoryReporting,
    ICustomerDirectoryService customerDirectory) : IAdminDashboardService
{
    public async Task<DashboardOperationsDto> GetOperationsAsync(
        IReadOnlySet<string> permissions,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow();
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);

        OrderAttentionSummaryDto? orders = null;
        PaymentExceptionsSummaryDto? paymentExceptions = null;
        CatalogMetricsSnapshot? catalog = null;
        InventoryAlertsSummaryDto? alerts = null;
        CustomerMetricsSnapshot? customers = null;

        if (permissions.Contains(AdminPermissions.OrdersRead))
        {
            orders = await TryLoadAsync("orders", () => ordersReporting.GetAttentionSummaryAsync(10, 8, cancellationToken), errors);
            paymentExceptions = await TryLoadAsync("payments", () => paymentsReporting.GetPaymentExceptionsAsync(15, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.CatalogRead))
        {
            catalog = await TryLoadAsync("catalog", () => catalogReporting.GetMetricsAsync(6, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.InventoryRead))
        {
            alerts = await TryLoadAsync("inventory", () => inventoryReporting.GetAlertsSummaryAsync(null, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.CustomersRead))
        {
            var window = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, "30d", null, null);
            customers = await TryLoadAsync("customers", () => customerDirectory.GetMetricsAsync(window.FromUtc, window.ToUtc, 6, cancellationToken), errors);
        }

        return new DashboardOperationsDto(
            now,
            storeOptions.Currency,
            storeOptions.TimeZoneId,
            orders,
            paymentExceptions,
            catalog,
            alerts,
            customers,
            errors);
    }

    public async Task<DashboardAnalyticsDto> GetAnalyticsAsync(
        IReadOnlySet<string> permissions,
        string? preset,
        DateOnly? fromDate,
        DateOnly? toDate,
        CancellationToken cancellationToken = default)
    {
        var window = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);

        ConfirmedRevenueAnalyticsDto? revenue = null;
        OrdersPeriodAnalyticsDto? orders = null;
        CatalogMetricsSnapshot? catalog = null;
        InventoryReportingSummaryDto? inventory = null;
        CustomerMetricsSnapshot? customers = null;

        if (permissions.Contains(AdminPermissions.ReportsSalesRead) || permissions.Contains(AdminPermissions.OrdersRead))
        {
            revenue = await TryLoadAsync("revenue", () => paymentsReporting.GetConfirmedRevenueAnalyticsAsync(window.FromUtc, window.ToUtc, window.TimeZone, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.ReportsOrdersRead) || permissions.Contains(AdminPermissions.OrdersRead) || permissions.Contains(AdminPermissions.ReportsSalesRead))
        {
            orders = await TryLoadAsync("orders", () => ordersReporting.GetPeriodAnalyticsAsync(window.FromUtc, window.ToUtc, window.TimeZone, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.CatalogRead) || permissions.Contains(AdminPermissions.ReportsCatalogRead))
        {
            catalog = await TryLoadAsync("catalog", () => catalogReporting.GetMetricsAsync(5, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.InventoryRead) || permissions.Contains(AdminPermissions.ReportsInventoryRead))
        {
            inventory = await TryLoadAsync("inventory", () => inventoryReporting.GetReportingSummaryAsync(window.FromUtc, window.ToUtc, cancellationToken), errors);
        }

        if (permissions.Contains(AdminPermissions.CustomersRead) || permissions.Contains(AdminPermissions.ReportsCustomersRead))
        {
            customers = await TryLoadAsync("customers", () => customerDirectory.GetMetricsAsync(window.FromUtc, window.ToUtc, 6, cancellationToken), errors);
        }

        return new DashboardAnalyticsDto(
            window.Preset,
            window.Currency,
            window.TimeZoneId,
            window.FromLocalDate,
            window.ToLocalDate,
            window.FromUtc,
            window.ToUtc,
            revenue,
            orders,
            catalog,
            inventory,
            customers,
            errors);
    }

    private static async Task<T?> TryLoadAsync<T>(
        string section,
        Func<Task<T>> loader,
        IDictionary<string, string> errors) where T : class
    {
        try
        {
            return await loader();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            errors[section] = ex.Message;
            return null;
        }
    }
}
