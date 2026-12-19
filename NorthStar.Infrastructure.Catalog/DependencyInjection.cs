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

        services.AddOptions<SemanticSearchOptions>()
            .Bind(configuration.GetSection(SemanticSearchOptions.SectionName))
            .PostConfigure(opts =>
            {
                // Safely map User Secrets / environment key SEMANTIC_SEARCH_API_KEY (and Google fallbacks)
                // when SemanticSearch:ApiKey is not directly populated. Never log or expose the secret.
                if (string.IsNullOrWhiteSpace(opts.ApiKey))
                {
                    opts.ApiKey = ResolveConfiguredApiKey(configuration);
                }
            })
            .ValidateOnStart();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<SemanticSearchOptions>, SemanticSearchOptionsValidator>());

        services.AddHttpClient(HttpEmbeddingProviderBase.HttpClientName);
        services.TryAddSingleton<EmbeddingCircuitBreaker>();

        var semanticBound = configuration.GetSection(SemanticSearchOptions.SectionName).Get<SemanticSearchOptions>() ?? new SemanticSearchOptions();
        if (semanticBound.Enabled)
        {
            if (SemanticEmbeddingProviders.IsGoogle(semanticBound.Provider))
            {
                services.TryAddSingleton<IEmbeddingProvider, GoogleGeminiEmbeddingProvider>();
            }
            else if (string.Equals(semanticBound.Provider, SemanticEmbeddingProviders.Ollama, StringComparison.OrdinalIgnoreCase))
            {
                services.TryAddSingleton<IEmbeddingProvider, OllamaEmbeddingProvider>();
            }
            else
            {
                services.TryAddSingleton<IEmbeddingProvider, OpenAiCompatibleEmbeddingProvider>();
            }
        }
        else
        {
            services.TryAddSingleton<IEmbeddingProvider>(NullEmbeddingProvider.Instance);
        }

        services.TryAddSingleton<CachedQueryEmbeddingService>();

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

            services.AddSingleton<ProductEmbeddingDiagnostics>();
            services.AddSingleton<ProductEmbeddingQueue>();
            services.AddSingleton<IProductEmbeddingQueue>(sp => sp.GetRequiredService<ProductEmbeddingQueue>());
            services.AddScoped<ProductEmbeddingBackfillProcessor>();

            services.AddSingleton<IProductSearchService, ElasticsearchProductSearchService>();
            services.AddScoped<IProductSearchIndexer, ElasticsearchProductIndexer>();
            services.Replace(ServiceDescriptor.Scoped<IProductSearchSynchronizer, ElasticsearchProductSynchronizer>());
            services.AddHostedService<ElasticsearchStartupHostedService>();

            if (semanticBound.Enabled && semanticBound.EnableBackgroundEmbeddingWorker)
            {
                services.AddHostedService<ProductEmbeddingBackgroundService>();
            }
        }
        else
        {
            services.TryAddSingleton<IProductEmbeddingQueue>(NullProductEmbeddingQueue.Instance);
        }

        string[] healthTags = bound.Enabled ? ["ready", "search"] : ["search"];
        services.AddHealthChecks().AddCheck<ElasticsearchHealthCheck>(
            ElasticsearchHealthCheckName,
            failureStatus: AppHealthStatus.Degraded,
            tags: healthTags,
            timeout: TimeSpan.FromSeconds(5));
    }

    private static string? ResolveConfiguredApiKey(IConfiguration configuration)
    {
        string?[] candidates =
        [
            configuration["SEMANTIC_SEARCH_API_KEY"],
            configuration["GOOGLE_API_KEY"],
            configuration["GEMINI_API_KEY"]
        ];

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
                return candidate.Trim();
        }

        return null;
    }
}
