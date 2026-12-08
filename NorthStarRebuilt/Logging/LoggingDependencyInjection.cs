using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NorthStar.Application.Common;
using NorthStarRebuilt.Logging.Configuration;
using NorthStarRebuilt.Logging.Persistence;
using NorthStarRebuilt.Logging.Retention;
using Serilog;

namespace NorthStarRebuilt.Logging;

internal static class LoggingDependencyInjection
{
    internal static IServiceCollection AddApplicationLogging(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var connectionString = configuration.GetConnectionString("Catalog");

        services.AddHttpContextAccessor();
        services.AddScoped<CorrelationContext>();
        services.AddScoped<ICorrelationContext>(sp => sp.GetRequiredService<CorrelationContext>());
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<DatabaseLoggingOptions>()
            .Bind(configuration.GetSection(DatabaseLoggingOptions.SectionName));

        services.AddOptions<LogRetentionOptions>()
            .Bind(configuration.GetSection(LogRetentionOptions.SectionName))
            .Validate(o => o.IsValid(), "LogRetention configuration values are out of valid bounds.")
            .ValidateOnStart();

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<LoggingDbContext>(options =>
                options.UseSqlServer(connectionString, LoggingDbContext.ConfigureSqlServer));
        }

        services.AddSingleton<LogRetentionCleaner>();
        services.AddHostedService<LogRetentionBackgroundService>();

        services.AddSerilog((serviceProvider, loggerConfiguration) =>
            SerilogSetup.ConfigureLogger(loggerConfiguration, configuration, environment, serviceProvider),
            preserveStaticLogger: true,
            writeToProviders: false);

        return services;
    }
}
