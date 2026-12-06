using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using NorthStar.Api.Common;
using NorthStar.Application.Auth;
using NorthStar.Infrastructure.Auth;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStarRebuilt.Authentication;

internal static class DependencyInjection
{
    internal static IServiceCollection AddApiAuthentication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddAccessTokenIssuance(configuration);
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, tokens) =>
            {
                bearer.MapInboundClaims = false;
                bearer.IncludeErrorDetails = false;
                bearer.SaveToken = false;
                bearer.TokenValidationParameters = tokens.Value.CreateValidationParameters();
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

        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(authenticatedWithSubject)
            // Default-deny for all matched endpoints missing [AllowAnonymous], while letting unmatched routes return 404.
            .SetFallbackPolicy(fallbackPolicy)
            .AddPolicy(AuthPolicies.Admin, policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(HasSubject).RequireRole(AuthRoles.Admin));

        return services;
    }

    private static bool HasSubject(AuthorizationHandlerContext context) =>
        context.User.FindFirstValue(AuthPolicies.SubjectClaim) is { Length: > 0 and <= 128 } subject &&
        !string.IsNullOrWhiteSpace(subject);
}
