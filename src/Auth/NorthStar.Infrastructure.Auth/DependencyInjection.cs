using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Auth.Staff;
using NorthStar.Application.Common.Auditing;
using NorthStar.Infrastructure.Auth.OAuth;
using NorthStar.Infrastructure.Auth.Staff;
using NorthStar.Infrastructure.Auth.Tokens;

namespace NorthStar.Infrastructure.Auth;

public static class DependencyInjection
{
    public static IServiceCollection AddAuthInfrastructure(this IServiceCollection services, string? connectionString, IConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<AuthDbContext>(options => ConfigureDatabase(options, connectionString));
        services.AddAuthentication();
        var dataProtection = services.AddDataProtection()
            .SetApplicationName("NorthStar.Auth")
            .SetDefaultKeyLifetime(TimeSpan.FromDays(Math.Clamp(configuration.GetValue("DataProtection:KeyLifetimeDays", 90), 7, 365)));
        var keyDirectory = configuration["DataProtection:KeyDirectory"];
        if (!string.IsNullOrWhiteSpace(keyDirectory))
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keyDirectory.Trim()));
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = TimeSpan.FromHours(1));
        services.Configure<PasswordHasherOptions>(options => options.IterationCount = 210_000);
        services.AddIdentityCore<IdentityUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 12;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddRoles<IdentityRole>()
            .AddEntityFrameworkStores<AuthDbContext>()
            .AddSignInManager()
            .AddDefaultTokenProviders();
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<IAuditWriter>(_ => NullAuditWriter.Instance);
        services.AddScoped<AuthProvisioning>();
        services.AddScoped<IAuthAccounts, IdentityAccounts>();
        services.AddScoped<IStaffAuthService, StaffAuthService>();
        services.AddScoped<IStaffSessionValidator, StaffSessionValidator>();
        services.AddScoped<ICustomerAccessValidator, CustomerAccessValidator>();
        services.AddScoped<IStaffManagementService, StaffManagementService>();
        services.AddScoped<ICustomerDirectoryService, CustomerDirectoryService>();
        services.TryAddScoped<IStaffInvitationEmailSender, UnavailableStaffInvitationEmailSender>();
        services.AddOptions<GoogleOAuthOptions>()
            .Bind(configuration.GetSection(GoogleOAuthOptions.SectionName))
            .Validate(options => options.IsValid(), "Set Authentication:Google:ClientId, ClientSecret, and ClientOrigin together. ClientOrigin must be an HTTPS origin or an HTTP loopback origin.")
            .ValidateOnStart();
        services.AddHttpClient<IExternalOAuthProvider, GoogleOAuthProvider>(client => client.Timeout = TimeSpan.FromSeconds(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.TryAddScoped<IPasswordResetEmailSender, UnavailablePasswordResetEmailSender>();
        services.AddOptions<RefreshTokenOptions>()
            .Bind(configuration.GetSection(RefreshTokenOptions.SectionName))
            .Validate(options => options.LifetimeDays is >= 1 and <= 90, "RefreshTokens:LifetimeDays must be between 1 and 90.")
            .ValidateOnStart();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();
        services.AddHostedService<RefreshTokenCleanupService>();
        return services;
    }

    public static IServiceCollection AddAccessTokenIssuance(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .Validate(options => IsConfiguredName(options.Issuer), "Jwt:Issuer must be set without surrounding whitespace.")
            .Validate(options => IsConfiguredName(options.Audience), "Jwt:Audience must be set without surrounding whitespace.")
            .Validate(options => options.HasValidSigningKey(), "Jwt:SecretKey must contain at least 32 bytes encoded as Base64.")
            .Validate(options => options.HasValidPreviousSigningKey(), "Jwt:PreviousSecretKey must contain at least 32 bytes encoded as Base64 when configured.")
            .Validate(options => options.AccessTokenExpirationMinutes is >= 1 and <= 60,
                "Jwt:AccessTokenExpirationMinutes must be between 1 and 60.")
            .ValidateOnStart();
        services.AddOptions<StaffJwtOptions>()
            .Bind(configuration.GetSection(StaffJwtOptions.SectionName))
            .Validate(options => IsConfiguredName(options.Audience), "StaffJwt:Audience must be set without surrounding whitespace.")
            .Validate(options => options.HasValidOptionalKeys(), "StaffJwt signing keys must be at least 32 bytes Base64 when configured.")
            .Validate(options => options.AccessTokenExpirationMinutes is >= 1 and <= 30,
                "StaffJwt:AccessTokenExpirationMinutes must be between 1 and 30.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IAccessTokenIssuer, JwtAccessTokenIssuer>();
        services.AddSingleton<IStaffAccessTokenIssuer, StaffJwtAccessTokenIssuer>();
        return services;
    }

    internal static void ConfigureDatabase(DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlServer(connectionString, sql => sql.MigrationsHistoryTable("__AuthMigrationsHistory", "dbo").CommandTimeout(30));

    private static bool IsConfiguredName(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length == value.Trim().Length;
}
