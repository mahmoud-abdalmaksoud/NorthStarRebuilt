using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;

namespace NorthStar.Api.Orders.Controllers;

[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status500InternalServerError)]
public abstract class OrdersControllerBase : ControllerBase
{
    protected string CurrentUserId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;
    protected bool IsAdmin =>
        User.HasClaim(AuthPolicies.TokenUseClaim, AuthPolicies.StaffTokenUseValue) &&
        User.HasClaim(AuthPolicies.PermissionClaim, NorthStar.Application.Common.Security.AdminPermissions.OrdersRead);

    protected bool CanManageOrders =>
        User.HasClaim(AuthPolicies.TokenUseClaim, AuthPolicies.StaffTokenUseValue) &&
        User.HasClaim(AuthPolicies.PermissionClaim, NorthStar.Application.Common.Security.AdminPermissions.OrdersManage);

    protected IActionResult Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);

    protected IActionResult RespondCreated<T>(Result<T> result, string routeName, Func<T, object> routeValues) =>
        result.IsSuccess
            ? CreatedAtRoute(routeName, routeValues(result.Value), result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
