using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NorthStar.Application.Admin.Audit;
using NorthStar.Application.Admin.System;
using NorthStar.Application.Common.Auditing;
using NorthStar.Infrastructure.Admin.Auditing;

namespace NorthStar.Infrastructure.Admin;

public static class DependencyInjection
{
    public static IServiceCollection AddAdminInfrastructure(
        this IServiceCollection services,
        string connectionString,
        IConfiguration configuration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        services.AddDbContext<AuditDbContext>(options => ConfigureAuditDatabase(options, connectionString));
        services.AddOptions<AuditOptions>()
            .Bind(configuration.GetSection(AuditOptions.SectionName))
            .Validate(o => o.RetentionDays is >= 30 and <= 3650, "Audit:RetentionDays must be between 30 and 3650.")
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IAuditWriter, SqlAuditWriter>();
        services.AddScoped<IAuditReadRepository, AuditReadRepository>();
        services.AddScoped<IAdminSystemReadinessService, AdminSystemReadinessService>();
        services.AddSingleton<AuditRetentionCleaner>();
        services.AddHostedService<AuditRetentionBackgroundService>();
        return services;
    }

    internal static void ConfigureAuditDatabase(DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlServer(connectionString, sql =>
            sql.MigrationsHistoryTable("__AuditMigrationsHistory", "dbo").CommandTimeout(30));
}
