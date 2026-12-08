using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.Dashboard;

namespace NorthStar.Api.Admin.Controllers;

[ApiController]
[Route("api/admin/dashboard")]
[Authorize(Policy = AuthPolicies.DashboardView)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminDashboardController(IAdminDashboardService dashboard) : ControllerBase
{
    private HashSet<string> CurrentPermissions =>
        User.FindAll(AuthPolicies.PermissionClaim).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);

    [HttpGet("operations")]
    [ProducesResponseType<DashboardOperationsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Operations(CancellationToken cancellationToken) =>
        Ok(await dashboard.GetOperationsAsync(CurrentPermissions, cancellationToken));

    [HttpGet("analytics")]
    [ProducesResponseType<DashboardAnalyticsDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Analytics(
        [FromQuery] string? preset = "30d",
        [FromQuery] DateOnly? fromDate = null,
        [FromQuery] DateOnly? toDate = null,
        CancellationToken cancellationToken = default) =>
        Ok(await dashboard.GetAnalyticsAsync(CurrentPermissions, preset, fromDate, toDate, cancellationToken));
}
