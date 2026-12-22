using System.Security.Claims;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Admin.Controllers;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.Audit;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Admin.Dashboard;
using NorthStar.Application.Admin.Reports;
using NorthStar.Application.Admin.System;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;
using NorthStar.Application.Common.Security;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Orders.Admin;
using NorthStar.Application.Orders.Queries;
using NorthStar.Application.Payments.Contracts;
using Xunit;

namespace NorthStar.Admin.Tests;

public sealed class AdminControllersUnitTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 21, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AdminAuditController_handles_search_get_export_and_error_responses()
    {
        var dto = new AuditEventDto(Guid.NewGuid(), FixedNow, "staff-1", "Ops", "sess-1", "a", "E", "1", "Succeeded", null, null, null, null, null, null);
        var sender = new StubSender
        {
            OnSend = req => req switch
            {
                SearchAuditEventsQuery => Result<AuditPagedResult>.Success(new AuditPagedResult([dto], 1, 25, 1)),
                GetAuditEventByIdQuery q when q.Id == dto.Id => Result<AuditEventDto>.Success(dto),
                GetAuditEventByIdQuery => Result<AuditEventDto>.Failure(new Error("admin.audit_not_found", "Missing", ErrorKind.NotFound)),
                ExportAuditEventsQuery q when q.Filter.Action == "fail" => Result<AuditCsvExportDto>.Failure(new Error("admin.export_failed", "Failed", ErrorKind.Unavailable)),
                ExportAuditEventsQuery => Result<AuditCsvExportDto>.Success(new AuditCsvExportDto("audit.csv", "col1\r\nval1\r\n", 1)),
                _ => throw new InvalidOperationException()
            }
        };

        var controller = WithUser(new AdminAuditController(sender), "staff-1", "Ops", "sess-1");

        var search = Assert.IsType<OkObjectResult>(await controller.Search(null, null, null, null, null, null, null, null, null));
        Assert.IsType<AuditPagedResult>(search.Value);

        var found = Assert.IsType<OkObjectResult>(await controller.GetById(dto.Id, CancellationToken.None));
        Assert.Equal(dto, found.Value);

        var notFound = Assert.IsType<ObjectResult>(await controller.GetById(Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(StatusCodes.Status404NotFound, notFound.StatusCode);

        var file = Assert.IsType<FileContentResult>(await controller.Export(null, null, null, null, null, null, null, null, null));
        Assert.Equal("text/csv; charset=utf-8", file.ContentType);
        Assert.Equal("audit.csv", file.FileDownloadName);
        Assert.Equal("col1\r\nval1\r\n", Encoding.UTF8.GetString(file.FileContents));

        var failedExport = Assert.IsType<ObjectResult>(await controller.Export(null, null, null, "fail", null, null, null, null, null));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failedExport.StatusCode);
    }

    [Fact]
    public async Task AdminCustomersController_handles_list_search_detail_suspend_and_reactivate()
    {
        var detail = new AdminCustomerDetailDto(
            "cust-1", "c@test.com", "Alice", FixedNow, false, "Active", null, null,
            1, 1, 50m, 0m, 50m, FixedNow.UtcDateTime, [], new OrdersPagedResult<AdminOrderListItemDto>([], 1, 10, 0));
        StaffActorContext? capturedActor = null;

        var service = new StubAdminCustomersService
        {
            OnGetDetail = id => id == "cust-1" ? detail : null,
            OnSuspend = (id, _, actor) =>
            {
                capturedActor = actor;
                return id == "cust-1"
                    ? Result<AdminCustomerDetailDto>.Success(detail with { Status = "Suspended" })
                    : Result<AdminCustomerDetailDto>.Failure(StaffErrors.CustomerNotFound);
            },
            OnReactivate = (id, _, _) => id == "cust-1"
                ? Result<AdminCustomerDetailDto>.Success(detail)
                : Result<AdminCustomerDetailDto>.Failure(StaffErrors.ReasonRequired)
        };

        var controller = WithUser(new AdminCustomersController(service), "staff-9", "Lead Ops", "sess-9");

        Assert.IsType<OkObjectResult>(await controller.List());
        Assert.IsType<OkObjectResult>(await controller.Search(new AdminCustomerSearchRequest(Search: "alice"), CancellationToken.None));

        Assert.IsType<OkObjectResult>(await controller.GetById("cust-1"));
        var missing = Assert.IsType<ObjectResult>(await controller.GetById("missing"));
        Assert.Equal(StatusCodes.Status404NotFound, missing.StatusCode);

        var suspended = Assert.IsType<OkObjectResult>(await controller.Suspend("cust-1", new CustomerStatusActionRequest("Fraud"), CancellationToken.None));
        Assert.Equal("Suspended", Assert.IsType<AdminCustomerDetailDto>(suspended.Value).Status);
        Assert.Equal(new StaffActorContext("staff-9", "Lead Ops", "sess-9"), capturedActor);

        var suspendMissing = Assert.IsType<ObjectResult>(await controller.Suspend("missing", new CustomerStatusActionRequest("Fraud"), CancellationToken.None));
        Assert.Equal(StatusCodes.Status404NotFound, suspendMissing.StatusCode);

        Assert.IsType<OkObjectResult>(await controller.Reactivate("cust-1", new CustomerStatusActionRequest("Verified"), CancellationToken.None));
        var reactivateInvalid = Assert.IsType<ObjectResult>(await controller.Reactivate("missing", new CustomerStatusActionRequest(""), CancellationToken.None));
        Assert.Equal(StatusCodes.Status400BadRequest, reactivateInvalid.StatusCode);
    }

    [Fact]
    public async Task AdminDashboardController_extracts_permission_claims_for_operations_and_analytics()
    {
        IReadOnlySet<string>? capturedOpsPerms = null;
        IReadOnlySet<string>? capturedAnalyticsPerms = null;
        var service = new StubAdminDashboardService
        {
            OnOperations = p => { capturedOpsPerms = p; return new DashboardOperationsDto(FixedNow, "USD", "UTC", null, null, null, null, null, new Dictionary<string, string>()); },
            OnAnalytics = p => { capturedAnalyticsPerms = p; return new DashboardAnalyticsDto("7d", "USD", "UTC", new DateOnly(2026, 11, 15), new DateOnly(2026, 11, 21), FixedNow.AddDays(-7), FixedNow, null, null, null, null, null, new Dictionary<string, string>()); }
        };

        var controller = WithUser(
            new AdminDashboardController(service),
            "staff-1", "Ops", "sess-1",
            AdminPermissions.OrdersRead, AdminPermissions.CatalogRead);

        Assert.IsType<OkObjectResult>(await controller.Operations(CancellationToken.None));
        Assert.IsType<OkObjectResult>(await controller.Analytics("7d"));
        Assert.Contains(AdminPermissions.OrdersRead, capturedOpsPerms!);
        Assert.Contains(AdminPermissions.CatalogRead, capturedAnalyticsPerms!);
    }

    [Fact]
    public async Task AdminReportsController_enforces_domain_permission_on_csv_export_and_routes_all_report_endpoints()
    {
        var exportCalled = false;
        var service = new StubAdminReportsService
        {
            OnExport = key =>
            {
                exportCalled = true;
                return key == "refunds"
                    ? Result<CsvExportPayload>.Failure(new Error("reports.failed", "Error", ErrorKind.Unavailable))
                    : Result<CsvExportPayload>.Success(new CsvExportPayload($"northstar-{key}.csv", "a,b\r\n1,2\r\n"));
            }
        };

        // Staff has reports.export and reports.sales.read, but NOT reports.customers.read
        var controller = WithUser(
            new AdminReportsController(service),
            "staff-1", "Analyst", "sess-1",
            AdminPermissions.ReportsExport, AdminPermissions.ReportsSalesRead, AdminPermissions.ReportsRefundsRead);

        Assert.IsType<OkObjectResult>(await controller.Sales());
        Assert.IsType<OkObjectResult>(await controller.Orders());
        Assert.IsType<OkObjectResult>(await controller.Products());
        Assert.IsType<OkObjectResult>(await controller.Categories());
        Assert.IsType<OkObjectResult>(await controller.Inventory());
        Assert.IsType<OkObjectResult>(await controller.Customers());
        Assert.IsType<OkObjectResult>(await controller.Refunds());
        Assert.IsType<OkObjectResult>(await controller.Wishlist());

        // Unknown report -> 404 before calling service
        var unknown = Assert.IsType<ObjectResult>(await controller.ExportCsv("unknown"));
        Assert.Equal(StatusCodes.Status404NotFound, unknown.StatusCode);
        Assert.False(exportCalled);

        // Missing specific domain permission -> 403 before calling service
        var forbidden = Assert.IsType<ObjectResult>(await controller.ExportCsv("customers"));
        Assert.Equal(StatusCodes.Status403Forbidden, forbidden.StatusCode);
        Assert.False(exportCalled);

        // Authorized domain permission -> 200 CSV file
        var csv = Assert.IsType<FileContentResult>(await controller.ExportCsv("sales"));
        Assert.Equal("text/csv; charset=utf-8", csv.ContentType);
        Assert.Equal("northstar-sales.csv", csv.FileDownloadName);
        Assert.True(exportCalled);

        // Service error propagation -> 503 ProblemDetails
        var failed = Assert.IsType<ObjectResult>(await controller.ExportCsv("refunds"));
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, failed.StatusCode);
    }

    [Fact]
    public async Task AdminSystemController_returns_readiness_snapshot()
    {
        var dto = new AdminSystemReadinessDto(FixedNow, "Healthy", "USD", "UTC", true, FixedNow.UtcDateTime, "Healthy", 0, 0, 0, []);
        var controller = WithUser(new AdminSystemController(new StubReadinessService(dto)), "staff-1", "Ops", "sess-1");

        var ok = Assert.IsType<OkObjectResult>(await controller.Readiness(CancellationToken.None));
        Assert.Equal(dto, ok.Value);
    }

    private static T WithUser<T>(T controller, string sub, string displayName, string sessionId, params string[] permissions)
        where T : ControllerBase
    {
        var claims = new List<Claim>
        {
            new(AuthPolicies.SubjectClaim, sub),
            new(AuthPolicies.StaffDisplayNameClaim, displayName),
            new(AuthPolicies.SessionIdClaim, sessionId)
        };
        claims.AddRange(permissions.Select(p => new Claim(AuthPolicies.PermissionClaim, p)));

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "Test"))
            }
        };
        return controller;
    }

    private sealed class StubSender : ISender
    {
        public Func<object, object>? OnSend { get; init; }
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)OnSend!.Invoke(request));
        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class StubAdminCustomersService : IAdminCustomersService
    {
        public Func<string, AdminCustomerDetailDto?>? OnGetDetail { get; init; }
        public Func<string, string, StaffActorContext, Result<AdminCustomerDetailDto>>? OnSuspend { get; init; }
        public Func<string, string, StaffActorContext, Result<AdminCustomerDetailDto>>? OnReactivate { get; init; }

        public Task<AdminCustomerPageDto> ListAsync(CustomerDirectoryFilter filter, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdminCustomerPageDto([], filter.Page, filter.PageSize, 0));
        public Task<AdminCustomerDetailDto?> GetDetailAsync(string customerId, int ordersPage = 1, int ordersPageSize = 10, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnGetDetail?.Invoke(customerId));
        public Task<Result<AdminCustomerDetailDto>> SuspendAsync(string customerId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnSuspend!.Invoke(customerId, reason, actor));
        public Task<Result<AdminCustomerDetailDto>> ReactivateAsync(string customerId, string reason, StaffActorContext actor, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnReactivate!.Invoke(customerId, reason, actor));
    }

    private sealed class StubAdminDashboardService : IAdminDashboardService
    {
        public Func<IReadOnlySet<string>, DashboardOperationsDto>? OnOperations { get; init; }
        public Func<IReadOnlySet<string>, DashboardAnalyticsDto>? OnAnalytics { get; init; }

        public Task<DashboardOperationsDto> GetOperationsAsync(IReadOnlySet<string> permissions, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnOperations!.Invoke(permissions));
        public Task<DashboardAnalyticsDto> GetAnalyticsAsync(IReadOnlySet<string> permissions, string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnAnalytics!.Invoke(permissions));
    }

    private sealed class StubAdminReportsService : IAdminReportsService
    {
        private static readonly ReportMetadataDto Meta = new("k", "30d", "USD", "UTC", new DateOnly(2026, 10, 23), new DateOnly(2026, 11, 21), FixedNow.AddDays(-30), FixedNow, FixedNow);
        private static readonly ConfirmedRevenueAnalyticsDto Rev = new(FixedNow.AddDays(-30), FixedNow, "USD", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, [], [], 0, null, "Healthy");
        private static readonly OrdersPeriodAnalyticsDto Ord = new(FixedNow.AddDays(-30), FixedNow, 0, 0, 0, 0, 0, 0, 0, new Dictionary<string, int>(), [], [], [], [], new Dictionary<Guid, int>(), 0, false);

        public Func<string, Result<CsvExportPayload>>? OnExport { get; init; }

        public Task<SalesReportDto> GetSalesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SalesReportDto(Meta, Rev, Ord));
        public Task<OrdersReportDto> GetOrdersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new OrdersReportDto(Meta, Ord));
        public Task<ProductsReportDto> GetProductsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProductsReportDto(Meta, [], [], false));
        public Task<CategoriesReportDto> GetCategoriesReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CategoriesReportDto(Meta, [], 0));
        public Task<InventoryReportDto> GetInventoryReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new InventoryReportDto(Meta, new InventoryReportingSummaryDto(FixedNow, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, []), new InventoryAlertsSummaryDto(FixedNow, 5, 0, 0, 0, 0, [], [], [])));
        public Task<CustomersPurchasingReportDto> GetCustomersReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new CustomersPurchasingReportDto(Meta, new CustomerMetricsSnapshot(0, 0, 0, 0, 0, []), []));
        public Task<RefundsReportDto> GetRefundsReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RefundsReportDto(Meta, 0, 0, 0, 0, [], new PaymentExceptionsSummaryDto(FixedNow, 0, 0, 0, 0, 0, null, "Healthy", [])));
        public Task<WishlistInsightsReportDto> GetWishlistReportAsync(string? preset, DateOnly? fromDate, DateOnly? toDate, CancellationToken cancellationToken = default) =>
            Task.FromResult(new WishlistInsightsReportDto(Meta, null, true, 0, 0, 0, 0, [], [], [], []));
        public Task<Result<CsvExportPayload>> ExportCsvAsync(string reportKey, string? preset, DateOnly? fromDate, DateOnly? toDate, string actorId, string? actorDisplayName, string? staffSessionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(OnExport!.Invoke(reportKey));
    }

    private sealed class StubReadinessService(AdminSystemReadinessDto dto) : IAdminSystemReadinessService
    {
        public Task<AdminSystemReadinessDto> CheckAsync(CancellationToken cancellationToken = default) => Task.FromResult(dto);
    }
}
