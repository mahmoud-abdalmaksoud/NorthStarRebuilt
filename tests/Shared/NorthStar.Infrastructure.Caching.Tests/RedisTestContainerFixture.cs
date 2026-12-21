using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Testcontainers.Redis;
using Xunit;

namespace NorthStar.Infrastructure.Caching.Tests;

public sealed class RedisTestContainerFixture : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:8-alpine")
        .WithCleanUp(true)
        .Build();

    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync() => await _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();

    public ServiceProvider BuildCacheServiceProvider(
        string instanceName,
        CapturingLoggerProvider loggerProvider,
        Dictionary<string, string?>? overrides = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:Redis"] = ConnectionString,
            ["Caching:Enabled"] = "true",
            ["Caching:EnableDiagnostics"] = "true",
            ["Caching:DefaultDistributedExpiration"] = "00:10:00",
            ["Caching:DefaultLocalExpiration"] = "00:00:30",
            ["Caching:MaximumPayloadBytes"] = "1048576",
            ["Caching:MaximumKeyLength"] = "1024",
            ["Caching:Redis:Enabled"] = "true",
            ["Caching:Redis:InstanceName"] = instanceName,
            ["Caching:Redis:ConnectTimeoutMilliseconds"] = "3000",
            ["Caching:Redis:SyncTimeoutMilliseconds"] = "1500",
            ["Caching:Redis:AsyncTimeoutMilliseconds"] = "1500",
            ["Caching:Redis:ConnectRetry"] = "2",
            ["Caching:Redis:AbortOnConnectFail"] = "false",
            ["Caching:Policies:Catalog.ProductDetails:DistributedExpiration"] = "00:10:00",
            ["Caching:Policies:Catalog.ProductDetails:LocalExpiration"] = "00:00:30",
            ["Caching:Policies:Catalog.ProductListing:DistributedExpiration"] = "00:02:00",
            ["Caching:Policies:Catalog.ProductListing:LocalExpiration"] = "00:00:30",
            ["Caching:Policies:Catalog.ProductReviews:DistributedExpiration"] = "00:02:00",
            ["Caching:Policies:Catalog.ProductReviews:LocalExpiration"] = "00:00:30",
            ["Caching:Policies:Catalog.Categories:DistributedExpiration"] = "00:30:00",
            ["Caching:Policies:Catalog.Categories:LocalExpiration"] = "00:00:30",
            ["Caching:Policies:Catalog.Brands:DistributedExpiration"] = "00:30:00",
            ["Caching:Policies:Catalog.Brands:LocalExpiration"] = "00:00:30"
        };

        if (overrides is not null)
        {
            foreach (var (key, value) in overrides)
            {
                settings[key] = value;
            }
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.SetMinimumLevel(LogLevel.Debug);
            builder.AddProvider(loggerProvider);
        });

        services.AddNorthStarCaching(configuration);
        configureServices?.Invoke(services);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}

[CollectionDefinition(Name)]
public sealed class RedisContainerCollection : ICollectionFixture<RedisTestContainerFixture>
{
    public const string Name = "RedisContainer";
}
