using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.Options;
using NorthStar.Api.Common;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Security;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Auth.Staff;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStarRebuilt.Authentication;

internal sealed class FreshMfaRequirement : IAuthorizationRequirement;

internal sealed class FreshMfaRequirementHandler(
    IOptions<StaffJwtOptions> staffOptions,
    TimeProvider timeProvider,
    IHostEnvironment environment) : AuthorizationHandler<FreshMfaRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, FreshMfaRequirement requirement)
    {
        if (!staffOptions.Value.RequireMfa && environment.IsDevelopment())
        {
            context.Succeed(requirement);
            return Task.CompletedTask;
        }

        var verifiedClaim = context.User.FindFirstValue(AuthPolicies.MfaVerifiedAtClaim);
        if (long.TryParse(verifiedClaim, out var epochSeconds))
        {
            var verifiedAt = DateTimeOffset.FromUnixTimeSeconds(epochSeconds);
            var window = TimeSpan.FromMinutes(Math.Clamp(staffOptions.Value.FreshMfaWindowMinutes, 1, 30));
            if (timeProvider.GetUtcNow() - verifiedAt <= window)
            {
                context.Succeed(requirement);
            }
        }

        return Task.CompletedTask;
    }
}

internal sealed class NorthStarAuthorizationMiddlewareResultHandler : IAuthorizationMiddlewareResultHandler
{
    private readonly AuthorizationMiddlewareResultHandler _fallback = new();

    public async Task HandleAsync(
        RequestDelegate next,
        HttpContext context,
        AuthorizationPolicy policy,
        PolicyAuthorizationResult authorizeResult)
    {
        if (authorizeResult.Forbidden &&
            authorizeResult.AuthorizationFailure?.FailedRequirements.OfType<FreshMfaRequirement>().Any() == true &&
            authorizeResult.AuthorizationFailure.FailedRequirements.All(r => r is FreshMfaRequirement))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(
                ApiHttpErrors.Create(context, StatusCodes.Status403Forbidden,
                    [new ApiError("auth.fresh_mfa_required", "Confirm your authenticator code to perform this sensitive action.")]),
                options: null,
                contentType: "application/problem+json",
                cancellationToken: context.RequestAborted);
            return;
        }

        await _fallback.HandleAsync(next, context, policy, authorizeResult);
    }
}

internal static class DependencyInjection
{
    internal static IServiceCollection AddApiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAccessTokenIssuance(configuration);
        services.AddSingleton<IAuthorizationHandler, FreshMfaRequirementHandler>();
        services.AddSingleton<IAuthorizationMiddlewareResultHandler, NorthStarAuthorizationMiddlewareResultHandler>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>, IOptions<StaffJwtOptions>, TimeProvider, IConfiguration>((bearer, customerTokens, staffTokens, timeProvider, runtimeConfig) =>
            {
                var enforceLiveCustomerSuspension = runtimeConfig.GetValue("Auth:EnforceLiveCustomerSuspension", true);
                bearer.MapInboundClaims = false;
                bearer.IncludeErrorDetails = false;
                bearer.SaveToken = false;
                bearer.TimeProvider = timeProvider;
                var validationParams = staffTokens.Value.CreateCombinedValidationParameters(customerTokens.Value);
                validationParams.LifetimeValidator = (notBefore, expires, _, parameters) =>
                {
                    var nowUtc = timeProvider.GetUtcNow().UtcDateTime;
                    var skew = parameters.ClockSkew;
                    if (expires is null || nowUtc > expires.Value.Add(skew))
                        return false;
                    if (notBefore is not null && nowUtc < notBefore.Value.Subtract(skew))
                        return false;
                    return true;
                };
                bearer.TokenValidationParameters = validationParams;
                bearer.Events = new JwtBearerEvents
                {
                    OnTokenValidated = async context =>
                    {
                        var principal = context.Principal;
                        var identity = principal?.Identity as ClaimsIdentity;
                        if (principal is null || identity is null)
                        {
                            context.Fail("Missing principal.");
                            return;
                        }

                        var tokenUse = principal.FindFirstValue(AuthPolicies.TokenUseClaim);
                        var aud = principal.FindFirstValue("aud");
                        var sub = principal.FindFirstValue(AuthPolicies.SubjectClaim);

                        if (string.Equals(tokenUse, AuthPolicies.StaffTokenUseValue, StringComparison.Ordinal))
                        {
                            if (!string.Equals(aud, staffTokens.Value.Audience, StringComparison.Ordinal) ||
                                !string.Equals(principal.FindFirstValue(AuthPolicies.AmrClaim), AuthPolicies.AmrMfaValue, StringComparison.Ordinal) ||
                                string.IsNullOrWhiteSpace(sub) ||
                                !Guid.TryParse(principal.FindFirstValue(AuthPolicies.SessionIdClaim), out var sid) ||
                                !int.TryParse(principal.FindFirstValue(AuthPolicies.PermissionVersionClaim), out var pver))
                            {
                                context.Fail("Invalid staff token claims.");
                                return;
                            }

                            var validator = context.HttpContext.RequestServices.GetRequiredService<IStaffSessionValidator>();
                            var isBackgroundPoll = string.Equals(
                                context.HttpContext.Request.Headers["X-Background-Poll"], "1", StringComparison.Ordinal);

                            var validation = await validator.ValidateAsync(sub, sid, pver, isBackgroundPoll, context.HttpContext.RequestAborted);
                            if (!validation.IsValid)
                            {
                                context.Fail(validation.FailureReason ?? "Staff session is no longer valid.");
                                return;
                            }

                            // Replace any untrusted static role/permission/mfa claims with live DB values.
                            foreach (var claim in identity.FindAll("role").Concat(identity.FindAll(ClaimTypes.Role)).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.PermissionClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.StaffRoleClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.MfaVerifiedAtClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.StaffDisplayNameClaim).ToArray())
                                identity.RemoveClaim(claim);

                            identity.AddClaim(new Claim(AuthPolicies.StaffDisplayNameClaim, validation.DisplayName));
                            identity.AddClaim(new Claim(AuthPolicies.MfaVerifiedAtClaim, validation.MfaVerifiedAtUtc.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture)));
                            foreach (var role in validation.Roles)
                                identity.AddClaim(new Claim(AuthPolicies.StaffRoleClaim, role));
                            foreach (var perm in validation.Permissions)
                                identity.AddClaim(new Claim(AuthPolicies.PermissionClaim, perm));
                        }
                        else
                        {
                            if (!string.Equals(aud, customerTokens.Value.Audience, StringComparison.Ordinal))
                            {
                                context.Fail("Invalid customer token audience.");
                                return;
                            }

                            // Strip static role and staff claims from customer tokens so admin privileges require verified staff sessions.
                            foreach (var claim in identity.FindAll("role").Concat(identity.FindAll(ClaimTypes.Role)).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.PermissionClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.StaffRoleClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.MfaVerifiedAtClaim).ToArray())
                                identity.RemoveClaim(claim);
                            foreach (var claim in identity.FindAll(AuthPolicies.StaffDisplayNameClaim).ToArray())
                                identity.RemoveClaim(claim);

                            if (enforceLiveCustomerSuspension && !string.IsNullOrWhiteSpace(sub))
                            {
                                var customerValidator = context.HttpContext.RequestServices.GetRequiredService<ICustomerAccessValidator>();
                                if (await customerValidator.IsSuspendedAsync(sub, context.HttpContext.RequestAborted))
                                {
                                    context.Fail("Customer account is suspended.");
                                    return;
                                }
                            }
                        }
                    }
                };
            });

        var authenticatedWithSubject = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser()
            .RequireAssertion(HasSubject)
            .Build();

        var fallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAssertion(context =>
                (context.Resource is HttpContext http && http.GetEndpoint() is null) ||
                (context.User.Identity?.IsAuthenticated == true && HasSubject(context)))
            .Build();

        var authBuilder = services.AddAuthorizationBuilder()
            .SetDefaultPolicy(authenticatedWithSubject)
            // Default-deny for all matched endpoints missing [AllowAnonymous], while letting unmatched routes return 404.
            .SetFallbackPolicy(fallbackPolicy)
            .AddPolicy(AuthPolicies.CustomerOnly, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasSubject)
                .RequireAssertion(IsCustomerPrincipal))
            .AddPolicy(AuthPolicies.StaffAny, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasSubject)
                .RequireAssertion(IsVerifiedStaffPrincipal))
            .AddPolicy(AuthPolicies.Admin, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasSubject)
                .RequireAssertion(IsVerifiedStaffPrincipal))
            .AddPolicy(AuthPolicies.FreshMfa, policy => policy
                .RequireAuthenticatedUser()
                .RequireAssertion(HasSubject)
                .RequireAssertion(IsVerifiedStaffPrincipal)
                .AddRequirements(new FreshMfaRequirement()));

        AddStaffPermissionPolicy(authBuilder, AuthPolicies.DashboardView, AdminPermissions.DashboardView);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.OrdersRead, AdminPermissions.OrdersRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.OrdersManage, AdminPermissions.OrdersManage);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.OrdersRefund, AdminPermissions.OrdersRefund, requireFreshMfa: true);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.CatalogRead, AdminPermissions.CatalogRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.CatalogManage, AdminPermissions.CatalogManage);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.InventoryRead, AdminPermissions.InventoryRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.InventoryManage, AdminPermissions.InventoryManage);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.InventoryReservationsManage, AdminPermissions.InventoryReservationsManage);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.CustomersRead, AdminPermissions.CustomersRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.CustomersManage, AdminPermissions.CustomersManage);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsSalesRead, AdminPermissions.ReportsSalesRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsOrdersRead, AdminPermissions.ReportsOrdersRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsCatalogRead, AdminPermissions.ReportsCatalogRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsInventoryRead, AdminPermissions.ReportsInventoryRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsCustomersRead, AdminPermissions.ReportsCustomersRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsRefundsRead, AdminPermissions.ReportsRefundsRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsWishlistRead, AdminPermissions.ReportsWishlistRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.ReportsExport, AdminPermissions.ReportsExport);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.StaffRead, AdminPermissions.StaffRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.StaffManage, AdminPermissions.StaffManage, requireFreshMfa: true);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.AuditRead, AdminPermissions.AuditRead);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.AuditExport, AdminPermissions.AuditExport);
        AddStaffPermissionPolicy(authBuilder, AuthPolicies.SystemHealthRead, AdminPermissions.SystemHealthRead);

        return services;
    }

    private static void AddStaffPermissionPolicy(
        AuthorizationBuilder builder,
        string policyName,
        string permission,
        bool requireFreshMfa = false)
    {
        builder.AddPolicy(policyName, policy =>
        {
            policy.RequireAuthenticatedUser()
                .RequireAssertion(HasSubject)
                .RequireAssertion(IsVerifiedStaffPrincipal)
                .RequireClaim(AuthPolicies.PermissionClaim, permission);

            if (requireFreshMfa)
                policy.AddRequirements(new FreshMfaRequirement());
        });
    }

    private static bool HasSubject(AuthorizationHandlerContext context) =>
        context.User.FindFirstValue(AuthPolicies.SubjectClaim) is { Length: > 0 and <= 128 } subject &&
        !string.IsNullOrWhiteSpace(subject);

    private static bool IsCustomerPrincipal(AuthorizationHandlerContext context) =>
        !string.Equals(context.User.FindFirstValue(AuthPolicies.TokenUseClaim), AuthPolicies.StaffTokenUseValue, StringComparison.Ordinal);

    private static bool IsVerifiedStaffPrincipal(AuthorizationHandlerContext context) =>
        string.Equals(context.User.FindFirstValue(AuthPolicies.TokenUseClaim), AuthPolicies.StaffTokenUseValue, StringComparison.Ordinal) &&
        string.Equals(context.User.FindFirstValue(AuthPolicies.AmrClaim), AuthPolicies.AmrMfaValue, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(context.User.FindFirstValue(AuthPolicies.SessionIdClaim)) &&
        context.User.HasClaim(c => c.Type == AuthPolicies.PermissionClaim);
}
