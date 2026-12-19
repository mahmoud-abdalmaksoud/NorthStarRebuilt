using Microsoft.Extensions.Options;

namespace NorthStar.Infrastructure.Catalog.Search;

public sealed class ElasticsearchOptions
{
    public const string SectionName = "Elasticsearch";

    public bool Enabled { get; set; }
    public string Url { get; set; } = "http://127.0.0.1:9200";
    public string Username { get; set; } = "elastic";
    public string? Password { get; set; }
    public string IndexAlias { get; set; } = "northstar-products";
    public string IndexPrefix { get; set; } = "northstar-products-v";
    public int RequestTimeoutSeconds { get; set; } = 10;
    public int NumberOfShards { get; set; } = 1;
    public int NumberOfReplicas { get; set; } = 0;
    public bool AutoIndexOnStartup { get; set; } = true;
    public bool RetainPreviousIndexOnReindex { get; set; } = true;
}

internal sealed class ElasticsearchOptionsValidator : IValidateOptions<ElasticsearchOptions>
{
    public ValidateOptionsResult Validate(string? name, ElasticsearchOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(options.Url) || !Uri.TryCreate(options.Url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            errors.Add("Elasticsearch:Url must be a valid absolute http or https URI when Elasticsearch is enabled.");
        }

        if (string.IsNullOrWhiteSpace(options.IndexAlias))
            errors.Add("Elasticsearch:IndexAlias is required when Elasticsearch is enabled.");

        if (string.IsNullOrWhiteSpace(options.IndexPrefix))
            errors.Add("Elasticsearch:IndexPrefix is required when Elasticsearch is enabled.");

        if (options.RequestTimeoutSeconds is < 1 or > 120)
            errors.Add("Elasticsearch:RequestTimeoutSeconds must be between 1 and 120.");

        if (options.NumberOfShards is < 1 or > 10)
            errors.Add("Elasticsearch:NumberOfShards must be between 1 and 10.");

        if (options.NumberOfReplicas is < 0 or > 5)
            errors.Add("Elasticsearch:NumberOfReplicas must be between 0 and 5.");

        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
