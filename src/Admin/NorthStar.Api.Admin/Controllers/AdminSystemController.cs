using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.System;

namespace NorthStar.Api.Admin.Controllers;

[ApiController]
[Route("api/admin/system")]
[Authorize(Policy = AuthPolicies.SystemHealthRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminSystemController(IAdminSystemReadinessService readiness) : ControllerBase
{
    [HttpGet("readiness")]
    [ProducesResponseType<AdminSystemReadinessDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Readiness(CancellationToken cancellationToken) =>
        Ok(await readiness.CheckAsync(cancellationToken));
}
