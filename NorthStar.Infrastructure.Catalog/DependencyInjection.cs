using Elastic.Clients.Elasticsearch;
using Elastic.Transport;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using NorthStar.Application.Catalog.Abstractions;
using NorthStar.Infrastructure.Catalog.Search;
using NorthStar.Persistence.Catalog;
using AppHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace NorthStar.Infrastructure.Catalog;

public static class DependencyInjection
{
    public const string ElasticsearchHealthCheckName = "elasticsearch";

    public static IServiceCollection AddCatalogInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = CatalogDatabaseConfiguration.GetConnectionString(configuration);
        services.AddCatalogPersistence(connectionString, CatalogDatabaseConfiguration.ConfigureSqlServer);
        services.AddHealthChecks().AddCheck<CatalogDatabaseHealthCheck>(
            "catalog-database", failureStatus: AppHealthStatus.Unhealthy, tags: ["ready"],
            timeout: TimeSpan.FromSeconds(5));

        services.AddElasticsearchCatalogSearch(configuration);
        return services;
    }

    private static void AddElasticsearchCatalogSearch(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<ElasticsearchOptions>()
            .Bind(configuration.GetSection(ElasticsearchOptions.SectionName))
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<ElasticsearchOptions>, ElasticsearchOptionsValidator>());

        var bound = configuration.GetSection(ElasticsearchOptions.SectionName).Get<ElasticsearchOptions>() ?? new ElasticsearchOptions();
        if (bound.Enabled)
        {
            services.AddSingleton(sp =>
            {
                var cfg = sp.GetRequiredService<IOptions<ElasticsearchOptions>>().Value;
                var settings = new ElasticsearchClientSettings(new Uri(cfg.Url))
                    .DefaultIndex(cfg.IndexAlias)
                    .RequestTimeout(TimeSpan.FromSeconds(Math.Clamp(cfg.RequestTimeoutSeconds, 2, 60)));

                if (!string.IsNullOrWhiteSpace(cfg.Username) && !string.IsNullOrWhiteSpace(cfg.Password))
                {
                    settings = settings.Authentication(new BasicAuthentication(cfg.Username, cfg.Password));
                }

                return new ElasticsearchClient(settings);
            });

            services.AddSingleton<IProductSearchService, ElasticsearchProductSearchService>();
            services.AddScoped<IProductSearchIndexer, ElasticsearchProductIndexer>();
            services.Replace(ServiceDescriptor.Scoped<IProductSearchSynchronizer, ElasticsearchProductSynchronizer>());
            services.AddHostedService<ElasticsearchStartupHostedService>();
        }

        services.AddHealthChecks().AddCheck<ElasticsearchHealthCheck>(
            ElasticsearchHealthCheckName,
            failureStatus: AppHealthStatus.Degraded,
            tags: ["ready", "search"],
            timeout: TimeSpan.FromSeconds(5));
    }
}
