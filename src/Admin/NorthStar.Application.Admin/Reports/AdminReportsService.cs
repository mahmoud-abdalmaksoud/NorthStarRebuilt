using System.Text;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Admin.Reporting;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Application.Wishlist.Contracts;

namespace NorthStar.Application.Admin.Reports;

public sealed record ReportMetadataDto(
    string ReportKey,
    string Preset,
    string Currency,
    string TimeZoneId,
    DateOnly FromLocalDate,
    DateOnly ToLocalDate,
    DateTimeOffset FromUtc,
    DateTimeOffset ToUtc,
    DateTimeOffset GeneratedAtUtc,
    string? CoverageNote = null);

public sealed record SalesReportDto(ReportMetadataDto Metadata, ConfirmedRevenueAnalyticsDto Revenue, OrdersPeriodAnalyticsDto Orders);
public sealed record OrdersReportDto(ReportMetadataDto Metadata, OrdersPeriodAnalyticsDto Orders);
public sealed record ProductsReportDto(ReportMetadataDto Metadata, IReadOnlyList<ProductSalesMetricDto> TopProducts, IReadOnlyList<ProductSalesMetricDto> DecliningProducts, bool HasPreviousPeriodHistory);
public sealed record CategoriesReportDto(ReportMetadataDto Metadata, IReadOnlyList<CategorySalesMetricDto> Categories, int UnassignedCategoryLineCount);
public sealed record InventoryReportDto(ReportMetadataDto Metadata, InventoryReportingSummaryDto Summary, InventoryAlertsSummaryDto Alerts);
public sealed record CustomersPurchasingReportDto(ReportMetadataDto Metadata, CustomerMetricsSnapshot Summary, IReadOnlyList<AdminCustomerListItemDto> TopCustomers);
public sealed record RefundsReportDto(ReportMetadataDto Metadata, decimal TotalRefundedAmount, int RefundCount, int PartialRefundCount, int ExternalRefundCount, IReadOnlyList<PaymentTransactionDto> Transactions, PaymentExceptionsSummaryDto Exceptions);

public sealed record EnrichedWishlistProductDto(
    Guid ProductId,
    string ProductName,
    string Sku,
    string? CategoryName,
    decimal CurrentPrice,
    bool IsActive,
    int CurrentSaveCount,
    int PeriodAdds,
    int PeriodRemoves,
    int NetPeriodDelta,
    int PreviousPeriodAdds,
    int PeriodUnitsSold);

public sealed record WishlistInsightsReportDto(
    ReportMetadataDto Metadata,
    DateTime? ActivityTrackingStartedAtUtc,
    bool HasFullPeriodCoverage,
    int TotalActiveSaves,
    int DistinctWishlistedProducts,
    int PeriodTotalAdds,
    int PeriodTotalRemoves,
    IReadOnlyList<EnrichedWishlistProductDto> MostWishlisted,
    IReadOnlyList<EnrichedWishlistProductDto> RisingProducts,
    IReadOnlyList<EnrichedWishlistProductDto> HighWishlistLowSalesOpportunities,
    IReadOnlyList<WishlistDailyActivityDto> DailyTrend);

public sealed record CsvExportPayload(string FileName, string Content);

public interface IAdminReportsService
{
    Task<SalesReportDto> GetSalesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<OrdersReportDto> GetOrdersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<ProductsReportDto> GetProductsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<CategoriesReportDto> GetCategoriesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<InventoryReportDto> GetInventoryReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<CustomersPurchasingReportDto> GetCustomersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<RefundsReportDto> GetRefundsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<WishlistInsightsReportDto> GetWishlistReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default);
    Task<Result<CsvExportPayload>> ExportCsvAsync(
        string reportKey,
        string? preset,
        DateOnly? fromDate,
        DateOnly? toDate,
        string actorId,
        string? actorDisplayName,
        string? staffSessionId,
        CancellationToken cancellationToken = default);
}

internal sealed class AdminReportsService(
    StoreReportingOptions storeOptions,
    TimeProvider timeProvider,
    IPaymentsReportingService paymentsReporting,
    IOrdersReportingService ordersReporting,
    ICatalogReportingService catalogReporting,
    IInventoryReportingService inventoryReporting,
    ICustomerDirectoryService customerDirectory,
    IAdminCustomersService adminCustomers,
    IWishlistInsightsService wishlistInsights,
    IAuditWriter auditWriter) : IAdminReportsService
{
    public async Task<SalesReportDto> GetSalesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var rev = await paymentsReporting.GetConfirmedRevenueAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        var ord = await ordersReporting.GetPeriodAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        return new SalesReportDto(BuildMeta("sales", w, $"Confirmed Stripe/payment receipts ledger. Reconciliation status: {rev.ReconciliationStatus}."), rev, ord);
    }

    public async Task<OrdersReportDto> GetOrdersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var ord = await ordersReporting.GetPeriodAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        return new OrdersReportDto(BuildMeta("orders", w), ord);
    }

    public async Task<ProductsReportDto> GetProductsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var ord = await ordersReporting.GetPeriodAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        var note = ord.HasPreviousPeriodHistory
            ? "Declining product comparison reflects the immediately preceding equal-duration period."
            : "Insufficient prior-period sales history for declining product comparison.";
        return new ProductsReportDto(BuildMeta("products", w, note), ord.TopProducts, ord.DecliningProducts, ord.HasPreviousPeriodHistory);
    }

    public async Task<CategoriesReportDto> GetCategoriesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var ord = await ordersReporting.GetPeriodAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        var note = ord.UnassignedCategoryLineCount > 0
            ? $"{ord.UnassignedCategoryLineCount} historical order line(s) predate category snapshotting or had no category and are grouped under 'Unknown'."
            : "All order lines in this window include checkout-time category snapshots.";
        return new CategoriesReportDto(BuildMeta("categories", w, note), ord.TopCategories, ord.UnassignedCategoryLineCount);
    }

    public async Task<InventoryReportDto> GetInventoryReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var summary = await inventoryReporting.GetReportingSummaryAsync(w.FromUtc, w.ToUtc, cancellationToken);
        var alerts = await inventoryReporting.GetAlertsSummaryAsync(null, cancellationToken);
        return new InventoryReportDto(BuildMeta("inventory", w, "Stock counts reflect active warehouses; movement counts reflect the selected reporting window."), summary, alerts);
    }

    public async Task<CustomersPurchasingReportDto> GetCustomersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var summary = await customerDirectory.GetMetricsAsync(w.FromUtc, w.ToUtc, 10, cancellationToken);
        var page = await adminCustomers.ListAsync(new CustomerDirectoryFilter(Page: 1, PageSize: 200), cancellationToken);
        var top = page.Items
            .OrderByDescending(c => c.ConfirmedNetSpend)
            .ThenByDescending(c => c.OrderCount)
            .Take(50)
            .ToArray();
        return new CustomersPurchasingReportDto(BuildMeta("customers", w, "Staff accounts are excluded. Spending reflects confirmed net receipts."), summary, top);
    }

    public async Task<RefundsReportDto> GetRefundsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var rev = await paymentsReporting.GetConfirmedRevenueAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);
        var exceptions = await paymentsReporting.GetPaymentExceptionsAsync(50, cancellationToken);
        return new RefundsReportDto(
            BuildMeta("refunds", w, "Includes full, partial, and externally initiated Stripe refunds recorded in the payment ledger."),
            rev.ConfirmedRefunds,
            rev.ConfirmedRefundCount,
            rev.PartialRefundCount,
            rev.ExternalRefundCount,
            rev.RefundTransactions,
            exceptions);
    }

    public async Task<WishlistInsightsReportDto> GetWishlistReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default)
    {
        var w = StoreDateRangeResolver.Resolve(storeOptions, timeProvider, preset, fromDate, toDate);
        var snapshot = await wishlistInsights.GetInsightsAsync(w.FromUtc, w.ToUtc, w.TimeZone, 50, cancellationToken);
        var ord = await ordersReporting.GetPeriodAnalyticsAsync(w.FromUtc, w.ToUtc, w.TimeZone, cancellationToken);

        var productIds = snapshot.MostWishlisted.Select(x => x.ProductId)
            .Concat(snapshot.RisingProducts.Select(x => x.ProductId))
            .Distinct()
            .ToArray();
        var products = await catalogReporting.GetProductsByIdsAsync(productIds, cancellationToken);

        EnrichedWishlistProductDto Enrich(WishlistProductMetricDto m)
        {
            products.TryGetValue(m.ProductId, out var p);
            var unitsSold = ord.UnitsSoldByProductId.GetValueOrDefault(m.ProductId, 0);
            return new EnrichedWishlistProductDto(
                m.ProductId,
                p?.Name ?? $"Product {m.ProductId:D}",
                p?.Sku ?? string.Empty,
                p?.CategoryName,
                p?.DiscountPrice ?? p?.BasePrice ?? 0m,
                p?.IsActive ?? false,
                m.CurrentSaveCount,
                m.PeriodAdds,
                m.PeriodRemoves,
                m.NetPeriodDelta,
                m.PreviousPeriodAdds,
                unitsSold);
        }

        var most = snapshot.MostWishlisted.Select(Enrich).ToArray();
        var rising = snapshot.RisingProducts.Select(Enrich).ToArray();
        var opportunities = most
            .Where(x => x.CurrentSaveCount >= 1 && (x.PeriodUnitsSold == 0 || x.CurrentSaveCount > x.PeriodUnitsSold))
            .OrderByDescending(x => x.CurrentSaveCount - x.PeriodUnitsSold)
            .ThenByDescending(x => x.CurrentSaveCount)
            .Take(20)
            .ToArray();

        var note = snapshot.HasFullPeriodCoverage
            ? "Aggregate wishlist trends (no private customer identifiers)."
            : snapshot.ActivityTrackingStartedAtUtc.HasValue
                ? $"Wishlist activity tracking started {snapshot.ActivityTrackingStartedAtUtc.Value:yyyy-MM-dd HH:mm} UTC; earlier dates in this window have partial coverage."
                : "No wishlist activity events recorded yet; active save totals reflect current wishlists.";

        return new WishlistInsightsReportDto(
            BuildMeta("wishlist", w, note),
            snapshot.ActivityTrackingStartedAtUtc,
            snapshot.HasFullPeriodCoverage,
            snapshot.TotalActiveSaves,
            snapshot.DistinctWishlistedProducts,
            snapshot.PeriodTotalAdds,
            snapshot.PeriodTotalRemoves,
            most,
            rising,
            opportunities,
            snapshot.DailyTrend);
    }

    public async Task<Result<CsvExportPayload>> ExportCsvAsync(
        string reportKey,
        string? preset,
        DateOnly? fromDate,
        DateOnly? toDate,
        string actorId,
        string? actorDisplayName,
        string? staffSessionId,
        CancellationToken cancellationToken = default)
    {
        var key = reportKey.Trim().ToLowerInvariant();
        var sb = new StringBuilder();
        var fileStamp = timeProvider.GetUtcNow().ToString("yyyyMMdd-HHmmss", global::System.Globalization.CultureInfo.InvariantCulture);

        switch (key)
        {
            case "sales":
                var sales = await GetSalesReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("LocalDate", "GrossReceipts", "Refunds", "NetReceipts", "CaptureCount", "RefundCount", "Currency"));
                foreach (var d in sales.Revenue.DailySeries)
                    sb.AppendLine(CsvSanitizer.JoinRow(d.LocalDate, d.GrossReceipts, d.Refunds, d.NetReceipts, d.CaptureCount, d.RefundCount, sales.Metadata.Currency));
                break;

            case "orders":
                var orders = await GetOrdersReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("LocalDate", "TotalOrders", "PaidOrders", "BookedGrossRevenue", "Currency"));
                foreach (var d in orders.Orders.DailySeries)
                    sb.AppendLine(CsvSanitizer.JoinRow(d.LocalDate, d.OrderCount, d.PaidOrderCount, d.BookedGrossRevenue, orders.Metadata.Currency));
                break;

            case "products":
                var products = await GetProductsReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("ProductId", "ProductName", "Sku", "CategoryName", "UnitsSold", "OrderCount", "BookedRevenue", "PreviousUnitsSold", "Currency"));
                foreach (var p in products.TopProducts)
                    sb.AppendLine(CsvSanitizer.JoinRow(p.ProductId, p.ProductName, p.Sku, p.CategoryName, p.UnitsSold, p.OrderCount, p.BookedRevenue, p.PreviousUnitsSold, products.Metadata.Currency));
                break;

            case "categories":
                var cats = await GetCategoriesReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("CategoryId", "CategoryName", "IsUnknownCategory", "UnitsSold", "OrderCount", "BookedRevenue", "Currency"));
                foreach (var c in cats.Categories)
                    sb.AppendLine(CsvSanitizer.JoinRow(c.CategoryId, c.CategoryName, c.IsUnknownCategory, c.UnitsSold, c.OrderCount, c.BookedRevenue, cats.Metadata.Currency));
                break;

            case "inventory":
                var inv = await GetInventoryReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("AlertType", "ProductId", "VariantId", "ProductName", "Sku", "Variant", "TotalOnHand", "TotalReserved", "FulfillableAvailable", "EffectiveThreshold"));
                foreach (var row in inv.Alerts.OutOfStockSkus.Concat(inv.Alerts.LowStockSkus).Concat(inv.Alerts.UnmappedSkus))
                    sb.AppendLine(CsvSanitizer.JoinRow(row.AlertType, row.ProductId, row.ProductVariantId, row.ProductName, row.Sku, row.VariantLabel, row.TotalOnHand, row.TotalReserved, row.MaxSingleWarehouseAvailable, row.EffectiveThreshold));
                break;

            case "customers":
                // Intentionally omit raw email/contact PII from analytics CSV exports; export CustomerId + aggregate purchasing metrics.
                var cust = await GetCustomersReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("CustomerId", "Status", "RegisteredAtUtc", "OrderCount", "PaidOrderCount", "ConfirmedGrossSpend", "ConfirmedRefunds", "ConfirmedNetSpend", "LastOrderAtUtc"));
                foreach (var c in cust.TopCustomers)
                    sb.AppendLine(CsvSanitizer.JoinRow(c.UserId, c.Status, c.RegisteredAtUtc?.ToString("O") ?? "Unknown", c.OrderCount, c.PaidOrderCount, c.ConfirmedGrossSpend, c.ConfirmedRefunds, c.ConfirmedNetSpend, c.LastOrderAtUtc?.ToString("O")));
                break;

            case "refunds":
                var refunds = await GetRefundsReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("OccurredAtUtc", "OrderId", "ProviderTransactionId", "Amount", "Currency", "IsPartialRefund", "IsExternallyInitiated", "Reason"));
                foreach (var r in refunds.Transactions)
                    sb.AppendLine(CsvSanitizer.JoinRow(r.ProviderOccurredAtUtc.ToString("O"), r.OrderId, r.ProviderTransactionId, r.Amount, r.Currency, r.IsPartialRefund, r.IsExternallyInitiated, r.Reason));
                break;

            case "wishlist":
                var wl = await GetWishlistReportAsync(preset, fromDate, toDate, cancellationToken);
                sb.AppendLine(CsvSanitizer.JoinRow("ProductId", "ProductName", "Sku", "CategoryName", "CurrentSaveCount", "PeriodAdds", "PeriodRemoves", "NetPeriodDelta", "PeriodUnitsSold"));
                foreach (var p in wl.MostWishlisted)
                    sb.AppendLine(CsvSanitizer.JoinRow(p.ProductId, p.ProductName, p.Sku, p.CategoryName, p.CurrentSaveCount, p.PeriodAdds, p.PeriodRemoves, p.NetPeriodDelta, p.PeriodUnitsSold));
                break;

            default:
                return Result<CsvExportPayload>.Failure(new Error("reports.not_found", $"Unknown report '{reportKey}'.", ErrorKind.NotFound));
        }

        await auditWriter.WriteAsync(new AuditEntry(
            Action: "reports.exported_csv",
            EntityType: "Report",
            EntityId: key,
            Result: "Succeeded",
            ActorId: actorId,
            ActorDisplayName: actorDisplayName,
            StaffSessionId: staffSessionId,
            AfterValues: new Dictionary<string, object?> { ["preset"] = preset ?? "30d", ["fromDate"] = fromDate?.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture), ["toDate"] = toDate?.ToString("yyyy-MM-dd", global::System.Globalization.CultureInfo.InvariantCulture) }), cancellationToken);

        return Result<CsvExportPayload>.Success(new CsvExportPayload($"northstar-{key}-report-{fileStamp}.csv", sb.ToString()));
    }

    private ReportMetadataDto BuildMeta(string key, ResolvedReportingWindow w, string? coverageNote = null) => new(
        key, w.Preset, w.Currency, w.TimeZoneId, w.FromLocalDate, w.ToLocalDate, w.FromUtc, w.ToUtc, timeProvider.GetUtcNow(), coverageNote);
}
