using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using NorthStar.Api.Auth.Contracts;
using NorthStar.Api.Common;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common;

namespace NorthStar.Api.Auth.Controllers;

[ApiController]
[Route("api/admin/auth")]
[Authorize(Policy = AuthPolicies.StaffAny)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
public sealed class StaffAuthController(IStaffAuthService staffAuth) : ControllerBase
{
    public const string RefreshCookieName = "ns_staff_refresh";
    public const string XsrfCookieName = "ns_staff_xsrf";
    public const string XsrfHeaderName = "X-XSRF-TOKEN";
    private const int CredentialBodyLimit = 8192;

    private string CurrentUserId => User.FindFirstValue(AuthPolicies.SubjectClaim)!;
    private Guid CurrentSessionId => Guid.TryParse(User.FindFirstValue(AuthPolicies.SessionIdClaim), out var sid) ? sid : Guid.Empty;

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("login")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffLoginChallengeDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login(StaffLoginRequest request, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();
        var result = await staffAuth.LoginAsync(request.Email, request.Password, ip, ua, cancellationToken);
        if (!result.IsSuccess)
            return ApiHttpErrors.FromApplication(HttpContext, result.Errors);

        var value = result.Value;
        if (value.DirectSession is { } envelope)
        {
            AppendStaffCookies(envelope);
            var publicAuth = new StaffPublicAuthResponse(
                envelope.AccessToken,
                envelope.AccessTokenExpiresAtUtc,
                envelope.Session,
                envelope.RecoveryCodes);
            return Ok(value with { Auth = publicAuth, DirectSession = null });
        }

        return Ok(value);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("mfa/enroll/begin")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffMfaEnrollmentDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> BeginMfaEnrollment(StaffChallengeRequest request, CancellationToken cancellationToken)
    {
        var result = await staffAuth.BeginMfaEnrollmentAsync(request.ChallengeId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("mfa/enroll/confirm")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffPublicAuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> ConfirmMfaEnrollment(StaffMfaCodeRequest request, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();
        var result = await staffAuth.ConfirmMfaEnrollmentAsync(request.ChallengeId, request.Code, ip, ua, cancellationToken);
        return RespondWithCookies(result);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("mfa/verify")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffPublicAuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> VerifyMfa(StaffMfaCodeRequest request, CancellationToken cancellationToken)
    {
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();
        var ua = Request.Headers.UserAgent.ToString();
        var result = await staffAuth.VerifyMfaAsync(request.ChallengeId, request.Code, ip, ua, cancellationToken);
        return RespondWithCookies(result);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("refresh")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffPublicAuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken)
    {
        if (!ValidateCsrfAndSameOrigin())
            return ApiHttpErrors.FromApplication(HttpContext, [StaffErrors.CsrfValidationFailed]);

        if (!Request.Cookies.TryGetValue(RefreshCookieName, out var refreshToken) || string.IsNullOrWhiteSpace(refreshToken))
        {
            ClearStaffCookies();
            return ApiHttpErrors.FromApplication(HttpContext, [StaffErrors.SessionInvalid]);
        }

        var result = await staffAuth.RefreshAsync(refreshToken, cancellationToken);
        if (!result.IsSuccess)
            ClearStaffCookies();
        return RespondWithCookies(result);
    }

    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("step-up")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffPublicAuthResponse>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> StepUpMfa(StaffStepUpRequest request, CancellationToken cancellationToken)
    {
        var result = await staffAuth.StepUpMfaAsync(CurrentUserId, CurrentSessionId, request.Code, cancellationToken);
        return RespondWithCookies(result);
    }

    [HttpGet("me")]
    [ProducesResponseType<StaffCurrentSessionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var result = await staffAuth.GetCurrentSessionAsync(CurrentUserId, CurrentSessionId, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var result = await staffAuth.LogoutAsync(CurrentUserId, CurrentSessionId, cancellationToken);
        ClearStaffCookies();
        return result.IsSuccess
            ? Ok()
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("logout-all")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<IActionResult> LogoutAll(CancellationToken cancellationToken)
    {
        var result = await staffAuth.LogoutAllAsync(CurrentUserId, CurrentSessionId, cancellationToken);
        ClearStaffCookies();
        return result.IsSuccess
            ? Ok()
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    [AllowAnonymous]
    [EnableRateLimiting(AuthPolicies.CredentialRateLimit)]
    [HttpPost("invitations/accept")]
    [RequestSizeLimit(CredentialBodyLimit)]
    [ProducesResponseType<StaffLoginChallengeDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> AcceptInvitation(AcceptStaffInvitationRequest request, CancellationToken cancellationToken)
    {
        var result = await staffAuth.AcceptInvitationAsync(request.Token, request.Password, request.DisplayName, cancellationToken);
        return result.IsSuccess
            ? Ok(result.Value)
            : ApiHttpErrors.FromApplication(HttpContext, result.Errors);
    }

    private IActionResult RespondWithCookies(Result<StaffSessionEnvelope> result)
    {
        if (!result.IsSuccess)
            return ApiHttpErrors.FromApplication(HttpContext, result.Errors);

        var envelope = result.Value;
        AppendStaffCookies(envelope);

        // Never serialize RefreshToken into JSON body!
        return Ok(new StaffPublicAuthResponse(
            envelope.AccessToken,
            envelope.AccessTokenExpiresAtUtc,
            envelope.Session,
            envelope.RecoveryCodes));
    }

    private void AppendStaffCookies(StaffSessionEnvelope envelope)
    {
        var xsrfToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

        Response.Cookies.Append(RefreshCookieName, envelope.RefreshToken, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/api/admin/auth",
            Expires = envelope.RefreshTokenExpiresAtUtc,
            IsEssential = true
        });

        Response.Cookies.Append(XsrfCookieName, xsrfToken, new CookieOptions
        {
            HttpOnly = false,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = envelope.RefreshTokenExpiresAtUtc,
            IsEssential = true
        });
    }

    private void ClearStaffCookies()
    {
        Response.Cookies.Delete(RefreshCookieName, new CookieOptions
        {
            HttpOnly = true,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/api/admin/auth"
        });
        Response.Cookies.Delete(XsrfCookieName, new CookieOptions
        {
            HttpOnly = false,
            Secure = Request.IsHttps,
            SameSite = SameSiteMode.Strict,
            Path = "/"
        });
    }

    private bool ValidateCsrfAndSameOrigin()
    {
        if (!string.Equals(Request.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.Ordinal))
            return false;

        if (!Request.Cookies.TryGetValue(XsrfCookieName, out var cookieXsrf) || string.IsNullOrWhiteSpace(cookieXsrf))
            return false;

        var headerXsrf = Request.Headers[XsrfHeaderName].ToString();
        if (string.IsNullOrWhiteSpace(headerXsrf))
            return false;

        var a = Encoding.UTF8.GetBytes(cookieXsrf);
        var b = Encoding.UTF8.GetBytes(headerXsrf);
        if (a.Length != b.Length || !CryptographicOperations.FixedTimeEquals(a, b))
            return false;

        if (Request.Headers.TryGetValue("Origin", out var origins) && origins.Count > 0)
        {
            if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out var originUri))
                return false;

            var expectedHost = Request.Host.Host;
            var expectedPort = Request.Host.Port;
            var sameOrigin = string.Equals(originUri.Host, expectedHost, StringComparison.OrdinalIgnoreCase) &&
                             (!expectedPort.HasValue || originUri.Port == expectedPort.Value);
            var loopback = originUri.IsLoopback && (string.Equals(expectedHost, "localhost", StringComparison.OrdinalIgnoreCase) || expectedHost is "127.0.0.1" or "::1");
            if (!sameOrigin && !loopback)
                return false;
        }

        return true;
    }
}
