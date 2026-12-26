using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Admin;
using NorthStar.Application.Admin.Audit;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Admin.Dashboard;
using NorthStar.Application.Admin.Reports;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Auditing;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;
using NorthStar.Application.Wishlist.Contracts;
using Xunit;

namespace NorthStar.Admin.Tests;

public sealed class AdminApplicationServicesUnitTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 21, 14, 0, 0, TimeSpan.Zero);
    private static readonly StaffActorContext Actor = new("staff-1", "Ops Admin", "sess-1");

    [Fact]
    public async Task Audit_handlers_clamp_pagination_return_not_found_and_export_sanitized_csv_with_audit_entry()
    {
        var eventId = Guid.NewGuid();
        var auditEvent = new AuditEventDto(
            eventId, FixedNow, "staff-1", "Ops Admin", "sess-1",
            "order.refunded", "Order", "ord-1", "Succeeded", "=CMD|' /C calc'!A0",
            null, null, "op-1", "corr-1", "trace-1");

        AuditSearchFilter? capturedFilter = null;
        var repo = new FakeAuditReadRepository
        {
            OnSearch = f =>
            {
                capturedFilter = f;
                return new AuditPagedResult([auditEvent], f.Page, f.PageSize, 1);
            },
            OnGetById = id => id == eventId ? auditEvent : null,
            OnExportBatch = (_, _) => [auditEvent]
        };
        var auditWriter = new CapturingAuditWriter();

        await using var provider = BuildProvider(auditRepo: repo, auditWriter: auditWriter);
        var sender = provider.GetRequiredService<ISender>();

        var search = await sender.Send(new SearchAuditEventsQuery(new AuditSearchFilter(Page: -5, PageSize: 500)));
        Assert.True(search.IsSuccess);
        Assert.NotNull(capturedFilter);
        Assert.Equal(1, capturedFilter!.Page);
        Assert.Equal(100, capturedFilter.PageSize);

        var found = await sender.Send(new GetAuditEventByIdQuery(eventId));
        Assert.True(found.IsSuccess);
        Assert.Equal(eventId, found.Value.Id);

        var missing = await sender.Send(new GetAuditEventByIdQuery(Guid.NewGuid()));
        Assert.False(missing.IsSuccess);
        Assert.Equal("admin.audit_not_found", Assert.Single(missing.Errors).Code);

        var exported = await sender.Send(new ExportAuditEventsQuery(
            new AuditSearchFilter(Action: "order.refunded"), Actor.ActorId, Actor.ActorDisplayName, Actor.StaffSessionId));
        Assert.True(exported.IsSuccess);
        Assert.Equal("northstar-audit-20261121-140000Z.csv", exported.Value.FileName);
        Assert.Equal(1, exported.Value.RowCount);
        Assert.Contains("'=CMD", exported.Value.Content); // formula injection neutralized
        var entry = Assert.Single(auditWriter.Entries);
        Assert.Equal("audit.exported", entry.Action);
        Assert.Equal(Actor.ActorId, entry.ActorId);
    }

    [Fact]
    public async Task AdminCustomersService_joins_spend_metrics_handles_empty_page_and_mutates_status()
    {
        var c1 = new CustomerDirectoryRecord("c1", "c1@test.com", "Alice", FixedNow.AddDays(-10), false, "Active", null, null);
        var c2 = new CustomerDirectoryRecord("c2", "c2@test.com", "Bob", null, true, "Suspended", FixedNow.AddDays(-1), "Fraud");
        var detail1 = new CustomerDetailRecord("c1", "c1@test.com", "Alice", FixedNow.AddDays(-10), false, "Suspended", FixedNow, Actor.ActorId, "Policy", "v2", []);

        var directory = new FakeCustomerDirectoryService
        {
            OnSearch = f => f.Status == "Empty"
                ? new CustomerDirectoryPage([], 1, 20, 0)
                : new CustomerDirectoryPage([c1, c2], 1, 20, 2),
            OnGetById = id => id == "c1" ? detail1 : null,
            OnSuspend = (id, _, _, _) => id == "c1"
                ? Result<CustomerDetailRecord>.Success(detail1)
                : Result<CustomerDetailRecord>.Failure(StaffErrors.CustomerNotFound),
            OnReactivate = (id, _, _, _) => id == "c1"
                ? Result<CustomerDetailRecord>.Success(detail1 with { Status = "Active" })
                : Result<CustomerDetailRecord>.Failure(StaffErrors.ReasonRequired)
        };

        var orders = new FakeOrdersReportingService
        {
            OnCustomerMetrics = _ => new Dictionary<string, CustomerOrderMetricsDto>
            {
                ["c1"] = new("c1", 3, 2, 150m, FixedNow.UtcDateTime),
                ["c2"] = new("c2", 1, 1, 40m, FixedNow.UtcDateTime)
            }
        };
        var payments = new FakePaymentsReportingService
        {
            OnCustomerSpending = _ => new Dictionary<string, CustomerSpendingDto>
            {
                ["c1"] = new("c1", 120m, 20m, 100m, 2, FixedNow.UtcDateTime)
                // c2 intentionally absent -> should fall back to booked spend (40m)
            }
        };

        await using var provider = BuildProvider(customers: directory, orders: orders, payments: payments);
        var service = provider.GetRequiredService<IAdminCustomersService>();

        var empty = await service.ListAsync(new CustomerDirectoryFilter(Status: "Empty"));
        Assert.Empty(empty.Items);

        var page = await service.ListAsync(new CustomerDirectoryFilter());
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(100m, page.Items[0].ConfirmedNetSpend);
        Assert.Equal(40m, page.Items[1].ConfirmedGrossSpend);
        Assert.Equal(40m, page.Items[1].ConfirmedNetSpend);

        Assert.Null(await service.GetDetailAsync("missing"));
        var detail = await service.GetDetailAsync("c1");
        Assert.NotNull(detail);
        Assert.Equal(100m, detail!.ConfirmedNetSpend);

        var suspendFail = await service.SuspendAsync("missing", "reason", Actor);
        Assert.False(suspendFail.IsSuccess);
        Assert.Equal(StaffErrors.CustomerNotFound.Code, Assert.Single(suspendFail.Errors).Code);

        var suspendOk = await service.SuspendAsync("c1", "Policy", Actor);
        Assert.True(suspendOk.IsSuccess);

        var reactivateFail = await service.ReactivateAsync("missing", "", Actor);
        Assert.False(reactivateFail.IsSuccess);

        var reactivateOk = await service.ReactivateAsync("c1", "Resolved", Actor);
        Assert.True(reactivateOk.IsSuccess);
    }

    [Fact]
    public async Task AdminDashboardService_gates_sections_by_permissions_isolates_errors_and_propagates_cancellation()
    {
        var orders = new FakeOrdersReportingService
        {
            OnAttentionSummary = () => throw new InvalidOperationException("Orders DB timeout")
        };
        var payments = new FakePaymentsReportingService();
        var catalog = new FakeCatalogReportingService();
        var inventory = new FakeInventoryReportingService();
        var customers = new FakeCustomerDirectoryService();

        await using var provider = BuildProvider(customers: customers, orders: orders, payments: payments, catalog: catalog, inventory: inventory);
        var dashboard = provider.GetRequiredService<IAdminDashboardService>();

        // No permissions -> nothing called, all sections null
        var emptyOps = await dashboard.GetOperationsAsync(new HashSet<string>());
        Assert.Null(emptyOps.Orders);
        Assert.Null(emptyOps.PaymentExceptions);
        Assert.Null(emptyOps.Catalog);
        Assert.Null(emptyOps.InventoryAlerts);
        Assert.Null(emptyOps.Customers);
        Assert.Empty(emptyOps.SectionErrors);

        // Full permissions -> orders failure isolated in SectionErrors, other sections still populate
        var allPerms = new HashSet<string>
        {
            AdminPermissions.OrdersRead,
            AdminPermissions.CatalogRead,
            AdminPermissions.InventoryRead,
            AdminPermissions.CustomersRead,
            AdminPermissions.ReportsSalesRead
        };
        var ops = await dashboard.GetOperationsAsync(allPerms);
        Assert.Null(ops.Orders);
        Assert.Equal("Orders DB timeout", ops.SectionErrors["orders"]);
        Assert.NotNull(ops.PaymentExceptions);
        Assert.NotNull(ops.Catalog);
        Assert.NotNull(ops.InventoryAlerts);
        Assert.NotNull(ops.Customers);

        // Read-only operational permissions must not grant analytics report sections (F-adc2ea021c)
        var restrictedAnalytics = await dashboard.GetAnalyticsAsync(allPerms, "7d", null, null);
        Assert.Equal("7d", restrictedAnalytics.Preset);
        Assert.NotNull(restrictedAnalytics.Revenue);
        Assert.NotNull(restrictedAnalytics.Orders);
        Assert.Null(restrictedAnalytics.Catalog);
        Assert.Null(restrictedAnalytics.Inventory);
        Assert.Null(restrictedAnalytics.Customers);

        // Full analytics report permissions populate all sections
        var reportPerms = new HashSet<string>(allPerms)
        {
            AdminPermissions.ReportsOrdersRead,
            AdminPermissions.ReportsCatalogRead,
            AdminPermissions.ReportsInventoryRead,
            AdminPermissions.ReportsCustomersRead
        };
        var analytics = await dashboard.GetAnalyticsAsync(reportPerms, "7d", null, null);
        Assert.Equal("7d", analytics.Preset);
        Assert.NotNull(analytics.Revenue);
        Assert.NotNull(analytics.Orders);
        Assert.NotNull(analytics.Catalog);
        Assert.NotNull(analytics.Inventory);
        Assert.NotNull(analytics.Customers);

        // OperationCanceledException must propagate rather than being caught into SectionErrors
        var cancelingOrders = new FakeOrdersReportingService { OnAttentionSummary = () => throw new OperationCanceledException() };
        await using var cancelingProvider = BuildProvider(orders: cancelingOrders);
        var cancelingDashboard = cancelingProvider.GetRequiredService<IAdminDashboardService>();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            cancelingDashboard.GetOperationsAsync(new HashSet<string> { AdminPermissions.OrdersRead }));
    }

    [Fact]
    public async Task AdminReportsService_builds_all_reports_enriches_wishlist_and_exports_audited_csv_without_customer_pii()
    {
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var auditWriter = new CapturingAuditWriter();

        var catalog = new FakeCatalogReportingService
        {
            OnProductsByIds = _ => new Dictionary<Guid, RecentCatalogProductDto>
            {
                [p1] = new(p1, "Classic Jacket", "SKU-1", 100m, 80m, true, "Outerwear", FixedNow.UtcDateTime)
                // p2 intentionally absent to exercise fallback product naming
            }
        };
        var orders = new FakeOrdersReportingService
        {
            OnPeriodAnalytics = () => SamplePeriodAnalytics(p1, hasPreviousHistory: true, unassignedCount: 2)
        };
        var wishlist = new FakeWishlistInsightsService
        {
            OnInsights = () => new WishlistInsightsSnapshotDto(
                FixedNow.AddDays(-30), FixedNow, FixedNow.UtcDateTime.AddDays(-10), false,
                15, 2, 12, 2,
                [
                    new WishlistProductMetricDto(p1, 10, 8, 1, 7, 3),
                    new WishlistProductMetricDto(p2, 5, 4, 1, 3, 1)
                ],
                [new WishlistProductMetricDto(p1, 10, 8, 1, 7, 3)],
                [new WishlistDailyActivityDto("2026-11-21", 2, 0, 2)])
        };
        var customers = new FakeCustomerDirectoryService
        {
            OnSearch = _ => new CustomerDirectoryPage(
                [new CustomerDirectoryRecord("cust-42", "secret-pii@example.test", "Secret Name", FixedNow, false, "Active", null, null)],
                1, 200, 1)
        };

        await using var provider = BuildProvider(
            customers: customers, orders: orders, catalog: catalog, wishlist: wishlist, auditWriter: auditWriter);
        var reports = provider.GetRequiredService<IAdminReportsService>();

        var productsReport = await reports.GetProductsReportAsync("30d", null, null);
        Assert.Contains("immediately preceding", productsReport.Metadata.CoverageNote);

        var categoriesReport = await reports.GetCategoriesReportAsync("30d", null, null);
        Assert.Contains("2 historical order line(s)", categoriesReport.Metadata.CoverageNote);

        var wishlistReport = await reports.GetWishlistReportAsync("30d", null, null);
        Assert.Equal(2, wishlistReport.MostWishlisted.Count);
        Assert.Equal(80m, wishlistReport.MostWishlisted[0].CurrentPrice); // discount price preferred
        Assert.StartsWith("Product ", wishlistReport.MostWishlisted[1].ProductName); // missing catalog product fallback
        Assert.Equal(2, wishlistReport.HighWishlistLowSalesOpportunities.Count); // both have saves > units sold
        Assert.Contains("partial coverage", wishlistReport.Metadata.CoverageNote);

        string[] keys = ["sales", "orders", "products", "categories", "inventory", "customers", "refunds", "wishlist"];
        foreach (var key in keys)
        {
            var export = await reports.ExportCsvAsync(key, "7d", null, null, Actor.ActorId, Actor.ActorDisplayName, Actor.StaffSessionId);
            Assert.True(export.IsSuccess, $"Expected CSV export for '{key}' to succeed.");
            Assert.StartsWith($"northstar-{key}-report-20261121-140000.csv", export.Value.FileName);
            if (key == "customers")
            {
                Assert.Contains("cust-42", export.Value.Content);
                Assert.DoesNotContain("secret-pii@example.test", export.Value.Content); // PII must never be exported
            }
        }
        Assert.Equal(8, auditWriter.Entries.Count);

        var unknown = await reports.ExportCsvAsync("nonexistent", "30d", null, null, Actor.ActorId, Actor.ActorDisplayName, Actor.StaffSessionId);
        Assert.False(unknown.IsSuccess);
        Assert.Equal("reports.not_found", Assert.Single(unknown.Errors).Code);
        Assert.Equal(8, auditWriter.Entries.Count); // failed export must not log succeeded audit
    }

    private static ServiceProvider BuildProvider(
        FakeAuditReadRepository? auditRepo = null,
        CapturingAuditWriter? auditWriter = null,
        FakeCustomerDirectoryService? customers = null,
        FakeOrdersReportingService? orders = null,
        FakePaymentsReportingService? payments = null,
        FakeCatalogReportingService? catalog = null,
        FakeInventoryReportingService? inventory = null,
        FakeWishlistInsightsService? wishlist = null)
    {
        return new ServiceCollection()
            .AddSingleton<TimeProvider>(new FixedTimeProvider(FixedNow))
            .AddSingleton<IAuditReadRepository>(auditRepo ?? new FakeAuditReadRepository())
            .AddSingleton<IAuditWriter>(auditWriter ?? new CapturingAuditWriter())
            .AddSingleton<ICustomerDirectoryService>(customers ?? new FakeCustomerDirectoryService())
            .AddSingleton<IOrdersReportingService>(orders ?? new FakeOrdersReportingService())
            .AddSingleton<IPaymentsReportingService>(payments ?? new FakePaymentsReportingService())
            .AddSingleton<ICatalogReportingService>(catalog ?? new FakeCatalogReportingService())
            .AddSingleton<IInventoryReportingService>(inventory ?? new FakeInventoryReportingService())
            .AddSingleton<IWishlistInsightsService>(wishlist ?? new FakeWishlistInsightsService())
            .AddAdminApplication(new StoreReportingOptions { Currency = "USD", TimeZoneId = "UTC" })
            .BuildServiceProvider();
    }

    private static OrdersPeriodAnalyticsDto SamplePeriodAnalytics(Guid p1, bool hasPreviousHistory, int unassignedCount) => new(
        FixedNow.AddDays(-30), FixedNow, 5, 4, 1, 0, 0, 0, 400m,
        new Dictionary<string, int> { ["Paid"] = 4 },
        [new OrdersDailyPointDto("2026-11-21", 5, 4, 400m)],
        [new ProductSalesMetricDto(p1, "Classic Jacket", "SKU-1", Guid.NewGuid(), "Outerwear", 2, 2, 160m, 1, 80m)],
        [],
        [new CategorySalesMetricDto(Guid.NewGuid(), "Outerwear", false, 2, 2, 160m)],
        new Dictionary<Guid, int> { [p1] = 2 },
        unassignedCount,
        hasPreviousHistory);

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class CapturingAuditWriter : IAuditWriter
    {
        public List<AuditEntry> Entries { get; } = [];
        public Task WriteAsync(AuditEntry entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAuditReadRepository : IAuditReadRepository
    {
        public Func<AuditSearchFilter, AuditPagedResult>? OnSearch { get; init; }
        public Func<Guid, AuditEventDto?>? OnGetById { get; init; }
        public Func<AuditSearchFilter, int, IReadOnlyList<AuditEventDto>>? OnExportBatch { get; init; }

        public Task<AuditPagedResult> SearchAsync(AuditSearchFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnSearch?.Invoke(filter) ?? new AuditPagedResult([], filter.Page, filter.PageSize, 0));
        public Task<AuditEventDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnGetById?.Invoke(id));
        public Task<IReadOnlyList<AuditEventDto>> ExportBatchAsync(AuditSearchFilter filter, int maxRows, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnExportBatch?.Invoke(filter, maxRows) ?? []);
    }

    private sealed class FakeCustomerDirectoryService : ICustomerDirectoryService
    {
        public Func<CustomerDirectoryFilter, CustomerDirectoryPage>? OnSearch { get; init; }
        public Func<string, CustomerDetailRecord?>? OnGetById { get; init; }
        public Func<string, string, string?, StaffActorContext, Result<CustomerDetailRecord>>? OnSuspend { get; init; }
        public Func<string, string, string?, StaffActorContext, Result<CustomerDetailRecord>>? OnReactivate { get; init; }

        public Task<CustomerDirectoryPage> SearchAsync(CustomerDirectoryFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnSearch?.Invoke(filter) ?? new CustomerDirectoryPage([], filter.Page, filter.PageSize, 0));
        public Task<CustomerDetailRecord?> GetByIdAsync(string userId, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnGetById?.Invoke(userId));
        public Task<IReadOnlyList<string>> FindMatchingCustomerIdsAsync(string searchTerm, int maxResults = 200, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyDictionary<string, CustomerDirectoryRecord>> GetByIdsAsync(IReadOnlyCollection<string> userIds, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, CustomerDirectoryRecord>>(new Dictionary<string, CustomerDirectoryRecord>());
        public Task<CustomerMetricsSnapshot> GetMetricsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, int recentLimit = 5, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CustomerMetricsSnapshot(10, 9, 1, 2, 0, []));
        public Task<Result<CustomerDetailRecord>> SuspendAsync(string userId, string reason, string? expectedVersion, StaffActorContext actor, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnSuspend!.Invoke(userId, reason, expectedVersion, actor));
        public Task<Result<CustomerDetailRecord>> ReactivateAsync(string userId, string reason, string? expectedVersion, StaffActorContext actor, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnReactivate!.Invoke(userId, reason, expectedVersion, actor));
    }

    private sealed class FakeOrdersReportingService : IOrdersReportingService
    {
        public Func<OrderAttentionSummaryDto>? OnAttentionSummary { get; init; }
        public Func<OrdersPeriodAnalyticsDto>? OnPeriodAnalytics { get; init; }
        public Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, CustomerOrderMetricsDto>>? OnCustomerMetrics { get; init; }

        public Task<OrderAttentionSummaryDto> GetAttentionSummaryAsync(int attentionLimit = 10, int recentLimit = 8, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnAttentionSummary?.Invoke() ?? new OrderAttentionSummaryDto(FixedNow, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], []));
        public Task<OrdersPeriodAnalyticsDto> GetPeriodAnalyticsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo storeTimeZone, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnPeriodAnalytics?.Invoke() ?? SamplePeriodAnalytics(Guid.Empty, false, 0));
        public Task<IReadOnlyDictionary<string, CustomerOrderMetricsDto>> GetCustomerMetricsAsync(IReadOnlyCollection<string> customerIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnCustomerMetrics?.Invoke(customerIds) ?? new Dictionary<string, CustomerOrderMetricsDto>());
        public Task<OrdersPagedResult<AdminOrderListItemDto>> ListForCustomerAsync(string customerId, int page = 1, int pageSize = 20, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OrdersPagedResult<AdminOrderListItemDto>([], page, pageSize, 0));
    }

    private sealed class FakePaymentsReportingService : IPaymentsReportingService
    {
        public Func<IReadOnlyCollection<string>, IReadOnlyDictionary<string, CustomerSpendingDto>>? OnCustomerSpending { get; init; }

        public Task<OrderPaymentLedgerDto> GetOrderLedgerAsync(Guid orderId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<ConfirmedRevenueAnalyticsDto> GetConfirmedRevenueAnalyticsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo storeTimeZone, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ConfirmedRevenueAnalyticsDto(
                fromUtc, toUtc, "USD", 500m, 50m, 450m, 5, 1, 1, 0, 0, 100m, 400m, 380m,
                [new RevenueDailyPointDto("2026-11-21", 500m, 50m, 450m, 5, 1)],
                [new PaymentTransactionDto(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "c1", "Refund", false, "Stripe", "re_1", 50m, "USD", true, false, false, "Damaged", FixedNow.UtcDateTime, FixedNow.UtcDateTime)],
                0, FixedNow.UtcDateTime, "Healthy"));
        public Task<IReadOnlyDictionary<string, CustomerSpendingDto>> GetCustomerSpendingAsync(IReadOnlyCollection<string> customerIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnCustomerSpending?.Invoke(customerIds) ?? new Dictionary<string, CustomerSpendingDto>());
        public Task<PaymentExceptionsSummaryDto> GetPaymentExceptionsAsync(int limit = 50, CancellationToken cancellationToken = default) =>
            Task.FromResult(new PaymentExceptionsSummaryDto(FixedNow, 0, 0, 0, 0, 0, FixedNow.UtcDateTime, "Healthy", []));
        public Task RecordReconciliationCheckpointAsync(string provider, string status, string? notes, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeCatalogReportingService : ICatalogReportingService
    {
        public Func<IReadOnlyCollection<Guid>, IReadOnlyDictionary<Guid, RecentCatalogProductDto>>? OnProductsByIds { get; init; }

        public Task<CatalogMetricsSnapshot> GetMetricsAsync(int recentLimit = 5, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CatalogMetricsSnapshot(20, 18, 2, 0, 5, 0, 0, []));
        public Task<IReadOnlyList<SellableCatalogSkuDto>> GetSellableSkusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<SellableCatalogSkuDto>>([]);
        public Task<IReadOnlyDictionary<Guid, RecentCatalogProductDto>> GetProductsByIdsAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnProductsByIds?.Invoke(productIds) ?? new Dictionary<Guid, RecentCatalogProductDto>());
    }

    private sealed class FakeInventoryReportingService : IInventoryReportingService
    {
        public Task<InventoryAlertsSummaryDto> GetAlertsSummaryAsync(Guid? warehouseId = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InventoryAlertsSummaryDto(
                FixedNow, 5, 1, 0, 0, 0,
                [new SkuStockAlertDto(Guid.NewGuid(), null, "Jacket", "SKU-1", null, 0, 0, 0, 0, 5, "OutOfStock", [])],
                [], []));
        public Task<InventoryReconciliationPreviewDto> PreviewReconciliationAsync(Guid? targetWarehouseId = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Result<InventoryReconciliationApplyResultDto>> ApplyReconciliationAsync(Guid batchId, Guid targetWarehouseId, string actorId, string? actorDisplayName, string? staffSessionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<InventoryReportingSummaryDto> GetReportingSummaryAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InventoryReportingSummaryDto(FixedNow, 1, 10, 100, 5, 95, 1, 0, 0, 2, 0, []));
    }

    private sealed class FakeWishlistInsightsService : IWishlistInsightsService
    {
        public Func<WishlistInsightsSnapshotDto>? OnInsights { get; init; }

        public Task<WishlistInsightsSnapshotDto> GetInsightsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeZoneInfo storeTimeZone, int topLimit = 20, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnInsights?.Invoke() ?? new WishlistInsightsSnapshotDto(fromUtc, toUtc, null, true, 0, 0, 0, 0, [], [], []));
    }
}
