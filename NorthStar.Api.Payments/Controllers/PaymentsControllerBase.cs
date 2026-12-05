using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;

namespace NorthStar.Api.Payments.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public abstract class PaymentsControllerBase : ControllerBase
{
    private const string AdminRole = "Admin";

    protected string CurrentUserId =>
        User.FindFirstValue(AuthPolicies.SubjectClaim)
        ?? throw new InvalidOperationException("Authenticated user subject claim is missing.");

    protected bool IsAdmin => User.IsInRole(AdminRole);

    protected IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
