using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Common;
using NorthStar.Application.Admin.Customers;
using NorthStar.Application.Auth.Staff;

namespace NorthStar.Api.Admin.Controllers;

public sealed record AdminCustomerSearchRequest(
    string? Search = null,
    string? Status = null,
    DateTimeOffset? RegisteredFromUtc = null,
    DateTimeOffset? RegisteredToUtc = null,
    int Page = 1,
    int PageSize = 20);

public sealed record CustomerStatusActionRequest([Required, MaxLength(500)] string Reason);

[ApiController]
[Route("api/admin/customers")]
[Authorize(Policy = AuthPolicies.CustomersRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AdminCustomersController(IAdminCustomersService customers) : ControllerBase
{
    private StaffActorContext CurrentActor => new(
        User.FindFirstValue(AuthPolicies.SubjectClaim) ?? "unknown",
        User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
        User.FindFirstValue(AuthPolicies.SessionIdClaim));

    [HttpGet]
    [ProducesResponseType<AdminCustomerPageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? status = null,
        [FromQuery] DateTimeOffset? registeredFromUtc = null,
        [FromQuery] DateTimeOffset? registeredToUtc = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken cancellationToken = default) =>
        Ok(await customers.ListAsync(new CustomerDirectoryFilter(null, status, registeredFromUtc, registeredToUtc, page, pageSize), cancellationToken));

    [HttpPost("search")]
    [ProducesResponseType<AdminCustomerPageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Search([FromBody] AdminCustomerSearchRequest request, CancellationToken cancellationToken) =>
        Ok(await customers.ListAsync(new CustomerDirectoryFilter(
            request.Search, request.Status, request.RegisteredFromUtc, request.RegisteredToUtc, request.Page, request.PageSize), cancellationToken));

    [HttpGet("{customerId}")]
    [ProducesResponseType<AdminCustomerDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(
        string customerId,
        [FromQuery] int ordersPage = 1,
        [FromQuery] int ordersPageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var detail = await customers.GetDetailAsync(customerId, ordersPage, ordersPageSize, cancellationToken);
        return detail is null
            ? ApiHttpErrors.Response(HttpContext, 404, [new ApiError("customers.not_found", "Customer was not found.")])
            : Ok(detail);
    }

    [Authorize(Policy = AuthPolicies.CustomersManage)]
    [HttpPost("{customerId}/suspend")]
    [ProducesResponseType<AdminCustomerDetailDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Suspend(string customerId, [FromBody] CustomerStatusActionRequest request, CancellationToken cancellationToken)
    {
        var result = await customers.SuspendAsync(customerId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.CustomersManage)]
    [HttpPost("{customerId}/reactivate")]
    [ProducesResponseType<AdminCustomerDetailDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reactivate(string customerId, [FromBody] CustomerStatusActionRequest request, CancellationToken cancellationToken)
    {
        var result = await customers.ReactivateAsync(customerId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }
}
