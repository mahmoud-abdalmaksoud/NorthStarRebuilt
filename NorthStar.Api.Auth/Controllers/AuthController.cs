using System.Security.Claims;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Auth.Contracts;
using NorthStar.Api.Common;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Commands;
using NorthStar.Application.Auth.Queries;
using NorthStar.Application.Common;

namespace NorthStar.Api.Auth.Controllers;

[ApiController]
[Route("api/auth")]
[Authorize]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
public sealed class AuthController(ISender sender) : ControllerBase
{
    private const string UserRoute = "Auth.UserById";
    private string CurrentUserId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("register")]
    [ProducesResponseType<AuthUser>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Register(CredentialsRequest request, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new RegisterUserCommand(request.Email, request.Password), cancellationToken);
        return result.IsSuccess
            ? CreatedAtRoute(UserRoute, new { userId = result.Value.Id }, result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("login")]
    [ProducesResponseType<AuthSession>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(CredentialsRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new LoginCommand(request.Email, request.Password), cancellationToken));

    [AllowAnonymous]
    [EnableCors(AuthPolicies.OAuthClient)]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("oauth/{provider}")]
    [Consumes("application/json")]
    [RequestSizeLimit(8192)]
    [ProducesResponseType<AuthSession>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> OAuthLogin(string provider, OAuthLoginRequest request, CancellationToken cancellationToken)
    {
        if (!string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.Ordinal) ||
            Request.Headers.Origin.Count != 1)
            return ApiHttpErrors.FromApplication(HttpContext, [AuthErrors.OAuthRequestForbidden]);

        return Respond(await sender.Send(new OAuthLoginCommand(provider, request.Code, Request.Headers.Origin.ToString()), cancellationToken));
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("refresh")]
    [ProducesResponseType<AuthSession>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh(RefreshTokenRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new RefreshTokenCommand(request.RefreshToken), cancellationToken));

    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(RefreshTokenRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new LogoutCommand(CurrentUserId, request.RefreshToken), cancellationToken));

    [HttpGet("me")]
    [ProducesResponseType<AuthUser>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetCurrentUserQuery(CurrentUserId), cancellationToken));

    [HttpGet("users/{userId}", Name = UserRoute)]
    [ProducesResponseType<AuthUser>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UserById(string userId, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new GetUserByIdQuery(userId, CurrentUserId), cancellationToken));

    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("change-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ChangePasswordCommand(CurrentUserId, request.CurrentPassword, request.NewPassword), cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("forgot-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ForgotPasswordCommand(request.Email), cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("reset-password")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ResetPasswordCommand(request.Email, request.Code, request.NewPassword), cancellationToken));

    [Authorize(Policy = AuthPolicies.Admin)]
    [HttpPost("users/{userId}/roles")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignRole(string userId, AssignRoleRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new AssignRoleCommand(CurrentUserId, userId, request.Role), cancellationToken));

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);

    private IActionResult Respond(Result<Unit> result) => result.IsSuccess
        ? Ok() : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
