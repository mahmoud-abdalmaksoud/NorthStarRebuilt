using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NorthStar.Api.Auth.Contracts;
using NorthStar.Api.Common;
using NorthStar.Application.Auth.Staff;

namespace NorthStar.Api.Auth.Controllers;

[ApiController]
[Route("api/admin/staff")]
[Authorize(Policy = AuthPolicies.StaffRead)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
public sealed class AdminStaffController(IStaffManagementService staffService) : ControllerBase
{
    private StaffActorContext CurrentActor => new(
        User.FindFirstValue(AuthPolicies.SubjectClaim)!,
        User.FindFirstValue(AuthPolicies.StaffDisplayNameClaim),
        User.FindFirstValue(AuthPolicies.SessionIdClaim));

    [HttpGet]
    [ProducesResponseType<StaffPagedResult>(StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? search,
        [FromQuery] string? role,
        [FromQuery] string? status,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var result = await staffService.ListAsync(search, role, status, page, pageSize, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [HttpGet("roles")]
    [ProducesResponseType<IReadOnlyList<StaffRoleDefinitionDto>>(StatusCodes.Status200OK)]
    public IActionResult Roles() => Ok(staffService.GetRoleDefinitions());

    [HttpGet("{staffId:guid}")]
    [ProducesResponseType<StaffDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetById(Guid staffId, CancellationToken cancellationToken)
    {
        var result = await staffService.GetByIdAsync(staffId, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("invitations")]
    [ProducesResponseType<StaffInvitationDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateInvitation(CreateStaffInvitationRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.CreateInvitationAsync(request.Email, request.DisplayName, request.Roles, CurrentActor, cancellationToken);
        return result.IsSuccess
            ? StatusCode(StatusCodes.Status201Created, result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("invitations/{invitationId:guid}/resend")]
    [ProducesResponseType<StaffInvitationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResendInvitation(Guid invitationId, CancellationToken cancellationToken)
    {
        var result = await staffService.ResendInvitationAsync(invitationId, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("invitations/{invitationId:guid}/revoke")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> RevokeInvitation(Guid invitationId, StaffReasonRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.RevokeInvitationAsync(invitationId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok() : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPut("{staffId:guid}/roles")]
    [ProducesResponseType<StaffDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateRoles(Guid staffId, UpdateStaffRolesRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.UpdateRolesAsync(staffId, request.Roles, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("{staffId:guid}/suspend")]
    [ProducesResponseType<StaffDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Suspend(Guid staffId, StaffReasonRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.SuspendAsync(staffId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("{staffId:guid}/reactivate")]
    [ProducesResponseType<StaffDetailDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> Reactivate(Guid staffId, StaffReasonRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.ReactivateAsync(staffId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("{staffId:guid}/revoke-sessions")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> RevokeSessions(Guid staffId, StaffReasonRequest request, CancellationToken cancellationToken)
    {
        var result = await staffService.RevokeAllSessionsAsync(staffId, request.Reason, CurrentActor, cancellationToken);
        return result.IsSuccess ? Ok() : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }
}
