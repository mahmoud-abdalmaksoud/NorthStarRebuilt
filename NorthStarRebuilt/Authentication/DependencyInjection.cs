using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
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
        services.AddCors(options => options.AddPolicy(AuthPolicies.OAuthClient, policy =>
        {
            var oauthOrigin = configuration["Authentication:Google:ClientOrigin"];
            if (!string.IsNullOrEmpty(oauthOrigin)) policy.WithOrigins(oauthOrigin);
            policy.WithMethods(HttpMethods.Post).WithHeaders("Content-Type", "X-Requested-With");
        }));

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
        services.AddAuthorizationBuilder()
            .SetDefaultPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser()
                .RequireAssertion(HasSubject).Build())
            .AddPolicy(AuthPolicies.Admin, policy => policy.RequireAuthenticatedUser()
                .RequireAssertion(HasSubject).RequireRole(AuthRoles.Admin));
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AuthPolicies.CredentialRateLimit, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.MapToIPv6().ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.OnRejected = (context, _) =>
            {
                if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                    context.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                var logger = context.HttpContext.RequestServices.GetService<ILoggerFactory>()?.CreateLogger("NorthStarRebuilt.Authentication.RateLimiting");
                logger?.LogWarning(
                    "Rate limit rejected request for {RequestMethod} {RequestPath}.",
                    context.HttpContext.Request.Method,
                    context.HttpContext.Request.Path.Value);
                return ValueTask.CompletedTask;
            };
        });
        return services;
    }

    private static bool HasSubject(AuthorizationHandlerContext context) =>
        context.User.FindFirstValue(AuthPolicies.SubjectClaim) is { Length: > 0 and <= 128 } subject &&
        !string.IsNullOrWhiteSpace(subject);
}
