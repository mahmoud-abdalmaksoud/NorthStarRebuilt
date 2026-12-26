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
    public const string RefreshCookieName = "ns_refresh";
    public const string RefreshTransportHeader = "X-Auth-Refresh-Transport";
    private const int CredentialRequestBodyLimitBytes = 8192;
    private string CurrentUserId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("register")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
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
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType<AuthSession>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Login(CredentialsRequest request, CancellationToken cancellationToken) =>
        RespondSession(await sender.Send(new LoginCommand(request.Email, request.Password), cancellationToken));

    [AllowAnonymous]
    [EnableCors(AuthPolicies.OAuthClient)]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("oauth/{provider}")]
    [Consumes("application/json")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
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

        return RespondSession(await sender.Send(new OAuthLoginCommand(provider, request.Code, Request.Headers.Origin.ToString()), cancellationToken));
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("refresh")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType<AuthSession>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var token = ResolveRefreshToken(request, out var fromCookie);
        var result = await sender.Send(new RefreshTokenCommand(token), cancellationToken);
        if (!result.IsSuccess && (fromCookie || UsesCookieRefreshTransport()))
            ClearRefreshCookie();
        return RespondSession(result, forceCookieTransport: fromCookie);
    }

    [Authorize(Policy = AuthPolicies.CustomerOnly)]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("logout")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest? request, CancellationToken cancellationToken)
    {
        var token = ResolveRefreshToken(request, out _);
        var result = await sender.Send(new LogoutCommand(CurrentUserId, token), cancellationToken);
        if (result.IsSuccess)
            ClearRefreshCookie();
        return Respond(result);
    }

    [Authorize(Policy = AuthPolicies.CustomerOnly)]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("logout-all")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
    {
        var result = await sender.Send(new LogoutAllCommand(CurrentUserId), cancellationToken);
        if (result.IsSuccess)
            ClearRefreshCookie();
        return Respond(result);
    }

    [Authorize(Policy = AuthPolicies.CustomerOnly)]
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

    [Authorize(Policy = AuthPolicies.CustomerOnly)]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("change-password")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ChangePassword(ChangePasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ChangePasswordCommand(CurrentUserId, request.CurrentPassword, request.NewPassword), cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("forgot-password")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> ForgotPassword(ForgotPasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ForgotPasswordCommand(request.Email), cancellationToken));

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("reset-password")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> ResetPassword(ResetPasswordRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new ResetPasswordCommand(request.Email, request.Code, request.NewPassword), cancellationToken));

    [Authorize(Policy = AuthPolicies.StaffManage)]
    [HttpPost("users/{userId}/roles")]
    [RequestSizeLimit(CredentialRequestBodyLimitBytes)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> AssignRole(string userId, AssignRoleRequest request, CancellationToken cancellationToken) =>
        Respond(await sender.Send(new AssignRoleCommand(CurrentUserId, userId, request.Role), cancellationToken));

    private IActionResult RespondSession(Result<AuthSession> result, bool forceCookieTransport = false)
    {
        if (!result.IsSuccess)
            return ApiHttpErrors.FromApplication(HttpContext, result.Errors);

        if (forceCookieTransport || UsesCookieRefreshTransport())
        {
            Response.Cookies.Append(RefreshCookieName, result.Value.RefreshToken, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Path = "/api/auth",
                Expires = result.Value.RefreshTokenExpiresAt,
                IsEssential = true
            });
            return Ok(new CookieAuthSessionResponse(
                result.Value.AccessToken,
                result.Value.AccessTokenExpiresAt,
                result.Value.RefreshTokenExpiresAt));
        }

        return Ok(result.Value);
    }

    private sealed record CookieAuthSessionResponse(
        string AccessToken,
        DateTimeOffset AccessTokenExpiresAt,
        DateTimeOffset RefreshTokenExpiresAt);

    private string ResolveRefreshToken(RefreshTokenRequest? request, out bool fromCookie)
    {
        fromCookie = false;
        if (!string.IsNullOrWhiteSpace(request?.RefreshToken))
            return request.RefreshToken;

        // Cookie transport requires explicit anti-CSRF header to block cross-site form/fetch forgery.
        if (string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.Ordinal) &&
            Request.Cookies.TryGetValue(RefreshCookieName, out var cookieToken) &&
            !string.IsNullOrWhiteSpace(cookieToken))
        {
            fromCookie = true;
            return cookieToken;
        }

        return request?.RefreshToken ?? string.Empty;
    }

    private bool UsesCookieRefreshTransport() =>
        string.Equals(Request.Headers[RefreshTransportHeader], "cookie", StringComparison.OrdinalIgnoreCase);

    private void ClearRefreshCookie()
    {
        if (Request.Cookies.ContainsKey(RefreshCookieName) || UsesCookieRefreshTransport())
        {
            Response.Cookies.Delete(RefreshCookieName, new CookieOptions
            {
                HttpOnly = true,
                Secure = Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Path = "/api/auth"
            });
        }
    }

    private IActionResult Respond<T>(Result<T> result) => result.IsSuccess
        ? Ok(result.Value) : ApiHttpErrors.FromApplication(HttpContext, result.Errors);

    private IActionResult Respond(Result<Unit> result) => result.IsSuccess
        ? Ok() : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
}
