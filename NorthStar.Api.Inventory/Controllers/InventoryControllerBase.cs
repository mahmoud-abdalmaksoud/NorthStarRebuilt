using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;

namespace NorthStar.Api.Inventory.Controllers;

[ApiController]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public abstract class InventoryControllerBase : ControllerBase
{
    protected string CurrentActorId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;

    protected IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);

    protected IActionResult RespondCreated<T>(Result<T> result, string routeName, Func<T, object> routeValues) =>
        result.IsSuccess
            ? CreatedAtRoute(routeName, routeValues(result.Value), result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
