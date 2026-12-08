using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.Reports;
using NorthStar.Application.Common.Security;

namespace NorthStar.Api.Admin.Controllers;

[ApiController]
[Route("api/admin/reports")]
[Authorize(Policy = AuthPolicies.StaffAny)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminReportsController(IAdminReportsService reports) : ControllerBase
{
    private static readonly Dictionary<string, string> ReportPermissions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sales"] = AdminPermissions.ReportsSalesRead,
        ["orders"] = AdminPermissions.ReportsOrdersRead,
        ["products"] = AdminPermissions.ReportsCatalogRead,
        ["categories"] = AdminPermissions.ReportsCatalogRead,
        ["inventory"] = AdminPermissions.ReportsInventoryRead,
        ["customers"] = AdminPermissions.ReportsCustomersRead,
        ["refunds"] = AdminPermissions.ReportsRefundsRead,
        ["wishlist"] = AdminPermissions.ReportsWishlistRead
    };

    [Authorize(Policy = AuthPolicies.ReportsSalesRead)]
    [HttpGet("sales")]
    [ProducesResponseType<SalesReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Sales([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetSalesReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsOrdersRead)]
    [HttpGet("orders")]
    [ProducesResponseType<OrdersReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Orders([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetOrdersReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsCatalogRead)]
    [HttpGet("products")]
    [ProducesResponseType<ProductsReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Products([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetProductsReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsCatalogRead)]
    [HttpGet("categories")]
    [ProducesResponseType<CategoriesReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Categories([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetCategoriesReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsInventoryRead)]
    [HttpGet("inventory")]
    [ProducesResponseType<InventoryReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Inventory([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetInventoryReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsCustomersRead)]
    [HttpGet("customers")]
    [ProducesResponseType<CustomersPurchasingReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Customers([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetCustomersReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsRefundsRead)]
    [HttpGet("refunds")]
    [ProducesResponseType<RefundsReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Refunds([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetRefundsReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsWishlistRead)]
    [HttpGet("wishlist")]
    [ProducesResponseType<WishlistInsightsReportDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Wishlist([FromQuery] string? preset = "30d", [FromQuery] DateOnly? fromDate = null, [FromQuery] DateOnly? toDate = null, CancellationToken ct = default) =>
        Ok(await reports.GetWishlistReportAsync(preset, fromDate, toDate, ct));

    [Authorize(Policy = AuthPolicies.ReportsExport)]
    [HttpGet("{reportKey}/export")]
    public async Task<IActionResult> ExportCsv(
        string reportKey,
        [FromQuery] string? preset = "30d",
        [FromQuery] DateOnly? fromDate = null,
        [FromQuery] DateOnly? toDate = null,
        CancellationToken ct = default)
    {
        if (!ReportPermissions.TryGetValue(reportKey, out var requiredPermission))
            return ApiHttpErrors.Response(HttpContext, 404, [new ApiError("reports.not_found", $"Unknown report '{reportKey}'.")]);

        // Enforce BOTH reports.export AND the specific domain report read permission!
        if (!User.HasClaim(AuthPolicies.PermissionClaim, requiredPermission))
        {
            return ApiHttpErrors.Response(HttpContext, 403,
                [new ApiError("auth.forbidden", $"Missing required permission '{requiredPermission}' to export the '{reportKey}' report.")]);
        }

        var result = await reports.ExportCsvAsync(
            reportKey,
            preset,
            fromDate,
            toDate,
            User.FindFirstValue(AuthPolicies.SubjectClaim) ?? "unknown",
            User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
            User.FindFirstValue(AuthPolicies.SessionIdClaim),
            ct);

        if (!result.IsSuccess)
            return ApiHttpErrors.FromApplication(HttpContext, result.Errors);

        return File(Encoding.UTF8.GetBytes(result.Value.Content), "text/csv; charset=utf-8", result.Value.FileName);
    }
}
