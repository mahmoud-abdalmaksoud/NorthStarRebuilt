using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NorthStar.Application.Common.Caching;
using NorthStar.Infrastructure.Caching.Configuration;
using NorthStar.Infrastructure.Caching.Diagnostics;
using NorthStar.Infrastructure.Caching.HealthChecks;
using NorthStar.Infrastructure.Caching.Redis;
using StackExchange.Redis;

namespace NorthStar.Infrastructure.Caching;

public static class DependencyInjection
{
    public const string RedisHealthCheckName = "redis";
    public const string CacheHealthTag = "cache";
    public const string ReadyHealthTag = "ready";

    public static IServiceCollection AddNorthStarCaching(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment? environment = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<CachingOptions>()
            .Bind(configuration.GetSection(CachingOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<CachingOptions>, CachingOptionsValidator>());

        var boundOptions = configuration.GetSection(CachingOptions.SectionName).Get<CachingOptions>() ?? new CachingOptions();
        var redisConnectionString = ResolveRedisConnectionString(configuration, boundOptions);
        var useRedis = boundOptions.Enabled && boundOptions.Redis.Enabled && !string.IsNullOrWhiteSpace(redisConnectionString);

        var availabilityTracker = new RedisAvailabilityTracker(useRedis);
        services.Replace(ServiceDescriptor.Singleton<IRedisAvailabilityTracker>(availabilityTracker));
        services.TryAddSingleton<CacheMetrics>();
        services.TryAddSingleton<HybridCacheEventSourceListener>();

        if (useRedis)
        {
            var redisConfig = BuildRedisConfigurationOptions(redisConnectionString!, boundOptions.Redis);
            var connectionProvider = new RedisConnectionProvider(redisConfig);
            services.Replace(ServiceDescriptor.Singleton<IRedisConnectionProvider>(connectionProvider));

            services.Configure<RedisCacheOptions>(redisOptions =>
            {
                redisOptions.InstanceName = boundOptions.Redis.InstanceName;
                redisOptions.ConfigurationOptions = redisConfig;
                redisOptions.ConnectionMultiplexerFactory = () => connectionProvider.GetMultiplexerAsync();
            });

            services.TryAddSingleton<RedisCache>();
            services.Replace(ServiceDescriptor.Singleton<IDistributedCache>(sp =>
                new ObservingDistributedCache(
                    sp.GetRequiredService<RedisCache>(),
                    sp.GetRequiredService<IRedisAvailabilityTracker>(),
                    sp.GetRequiredService<CacheMetrics>(),
                    sp.GetRequiredService<ILogger<ObservingDistributedCache>>(),
                    boundOptions.ResolveApplicationInstance())));
        }
        else
        {
            services.Replace(ServiceDescriptor.Singleton<IRedisConnectionProvider>(new RedisConnectionProvider(null)));
        }

        services.AddHybridCache(hybridOptions =>
        {
            hybridOptions.MaximumPayloadBytes = boundOptions.MaximumPayloadBytes;
            hybridOptions.MaximumKeyLength = boundOptions.MaximumKeyLength;
            hybridOptions.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                Expiration = boundOptions.DefaultDistributedExpiration,
                LocalCacheExpiration = boundOptions.DefaultLocalExpiration
            };
        });

        services.Replace(ServiceDescriptor.Singleton<IApplicationCache, HybridApplicationCache>());
        services.AddHostedService<CachingInitializationLogger>();

        services.TryAddSingleton<RedisHealthCheckCache>();
        services.AddHealthChecks().AddCheck<RedisHealthCheck>(
            name: RedisHealthCheckName,
            failureStatus: HealthStatus.Degraded,
            tags: [ReadyHealthTag, CacheHealthTag],
            timeout: TimeSpan.FromMilliseconds(Math.Clamp(boundOptions.Redis.HealthCheckTimeoutMilliseconds, 500, 10_000)));

        return services;
    }

    internal static string? ResolveRedisConnectionString(IConfiguration configuration, CachingOptions options) =>
        !string.IsNullOrWhiteSpace(options.Redis.ConnectionString)
            ? options.Redis.ConnectionString
            : configuration.GetConnectionString("Redis");

    internal static ConfigurationOptions BuildRedisConfigurationOptions(
        string connectionString,
        RedisCacheSettings settings)
    {
        var config = ConfigurationOptions.Parse(connectionString, ignoreUnknown: true);
        config.AbortOnConnectFail = settings.AbortOnConnectFail;
        config.ConnectTimeout = settings.ConnectTimeoutMilliseconds;
        config.SyncTimeout = settings.SyncTimeoutMilliseconds;
        config.AsyncTimeout = settings.AsyncTimeoutMilliseconds;
        config.ConnectRetry = settings.ConnectRetry;
        return config;
    }

    private sealed class CachingInitializationLogger(
        IOptions<CachingOptions> options,
        IRedisAvailabilityTracker redisAvailability,
        HybridCacheEventSourceListener listener,
        ILogger<CachingInitializationLogger> logger) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            _ = listener.InstanceToken;
            var cfg = options.Value;
            logger.LogCachingInitialized(
                cfg.Enabled,
                redisAvailability.IsConfigured,
                cfg.Redis.InstanceName,
                cfg.DefaultLocalExpiration,
                cfg.DefaultDistributedExpiration,
                cfg.ResolveApplicationInstance());
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
