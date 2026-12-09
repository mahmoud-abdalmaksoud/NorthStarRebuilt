using Microsoft.Extensions.Options;

namespace NorthStar.Infrastructure.Caching.Configuration;

public sealed class CachingOptions
{
    public const string SectionName = "Caching";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Enables detailed per-request cache diagnostics logs (request start, L1/L2 hit, miss, origin fetch, stampede join).
    /// Recommended true in Development and false in Production to minimize log volume.
    /// </summary>
    public bool EnableDiagnostics { get; set; }

    /// <summary>Default distributed (L2 Redis) expiration when a policy does not specify one.</summary>
    public TimeSpan DefaultDistributedExpiration { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Default local (L1 in-memory) expiration. Must remain strictly shorter than distributed expiration.</summary>
    public TimeSpan DefaultLocalExpiration { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Maximum serialized payload size in bytes accepted by HybridCache.</summary>
    public long MaximumPayloadBytes { get; set; } = 1024 * 1024; // 1 MiB

    /// <summary>Maximum allowed cache key length in characters.</summary>
    public int MaximumKeyLength { get; set; } = 1024;

    /// <summary>Optional explicit application instance identifier for structured logs. Defaults to machine name.</summary>
    public string? ApplicationInstance { get; set; }

    public RedisCacheSettings Redis { get; set; } = new();

    /// <summary>
    /// Named per-feature expiration policies (for example, "Catalog.ProductListing", "Catalog.Categories").
    /// </summary>
    public Dictionary<string, CachePolicySettings> Policies { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public (TimeSpan DistributedExpiration, TimeSpan LocalExpiration) ResolveExpiration(string? policyName)
    {
        if (!string.IsNullOrWhiteSpace(policyName) && Policies.TryGetValue(policyName, out var policy))
        {
            var distributed = policy.DistributedExpiration;
            var local = policy.LocalExpiration ?? DefaultLocalExpiration;
            if (local >= distributed)
            {
                local = TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerSecond, distributed.Ticks / 4));
            }

            return (distributed, local);
        }

        return (DefaultDistributedExpiration, DefaultLocalExpiration);
    }

    public string ResolveApplicationInstance() =>
        string.IsNullOrWhiteSpace(ApplicationInstance) ? Environment.MachineName : ApplicationInstance.Trim();
}

public sealed class RedisCacheSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Optional Redis connection string override. When omitted, ConnectionStrings:Redis is used.
    /// Never commit production credentials into appsettings.json.
    /// </summary>
    public string? ConnectionString { get; set; }

    /// <summary>
    /// Application-specific key prefix applied by StackExchangeRedisCache (for example, "northstar:").
    /// Module cache keys must omit this prefix to avoid namespace duplication.
    /// </summary>
    public string InstanceName { get; set; } = "northstar:";

    public int ConnectTimeoutMilliseconds { get; set; } = 3000;
    public int SyncTimeoutMilliseconds { get; set; } = 1500;
    public int AsyncTimeoutMilliseconds { get; set; } = 1500;
    public int ConnectRetry { get; set; } = 2;
    public bool AbortOnConnectFail { get; set; }
    public int HealthCheckTimeoutMilliseconds { get; set; } = 2000;
}

public sealed class CachePolicySettings
{
    public TimeSpan DistributedExpiration { get; set; } = TimeSpan.FromMinutes(10);
    public TimeSpan? LocalExpiration { get; set; }
}

public sealed class CachingOptionsValidator : IValidateOptions<CachingOptions>
{
    private const long MinPayloadBytes = 1024;
    private const long MaxPayloadBytesLimit = 64L * 1024 * 1024;
    private const int MinKeyLength = 64;
    private const int MaxKeyLengthLimit = 4096;

    public ValidateOptionsResult Validate(string? name, CachingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var failures = new List<string>();

        if (options.DefaultDistributedExpiration <= TimeSpan.Zero)
        {
            failures.Add("Caching:DefaultDistributedExpiration must be greater than zero.");
        }

        if (options.DefaultLocalExpiration <= TimeSpan.Zero)
        {
            failures.Add("Caching:DefaultLocalExpiration must be greater than zero.");
        }

        if (options.DefaultLocalExpiration >= options.DefaultDistributedExpiration)
        {
            failures.Add("Caching:DefaultLocalExpiration must be strictly shorter than Caching:DefaultDistributedExpiration.");
        }

        if (options.MaximumPayloadBytes is < MinPayloadBytes or > MaxPayloadBytesLimit)
        {
            failures.Add($"Caching:MaximumPayloadBytes must be between {MinPayloadBytes} and {MaxPayloadBytesLimit} bytes.");
        }

        if (options.MaximumKeyLength is < MinKeyLength or > MaxKeyLengthLimit)
        {
            failures.Add($"Caching:MaximumKeyLength must be between {MinKeyLength} and {MaxKeyLengthLimit} characters.");
        }

        if (options.Redis is null)
        {
            failures.Add("Caching:Redis section must not be null.");
        }
        else
        {
            if (options.Redis.InstanceName is not null && options.Redis.InstanceName.Any(char.IsWhiteSpace))
            {
                failures.Add("Caching:Redis:InstanceName must not contain whitespace.");
            }

            if (options.Redis.ConnectTimeoutMilliseconds is < 100 or > 30_000)
            {
                failures.Add("Caching:Redis:ConnectTimeoutMilliseconds must be between 100 and 30000.");
            }

            if (options.Redis.SyncTimeoutMilliseconds is < 100 or > 30_000)
            {
                failures.Add("Caching:Redis:SyncTimeoutMilliseconds must be between 100 and 30000.");
            }

            if (options.Redis.AsyncTimeoutMilliseconds is < 100 or > 30_000)
            {
                failures.Add("Caching:Redis:AsyncTimeoutMilliseconds must be between 100 and 30000.");
            }

            if (options.Redis.ConnectRetry is < 0 or > 10)
            {
                failures.Add("Caching:Redis:ConnectRetry must be between 0 and 10.");
            }

            if (options.Redis.HealthCheckTimeoutMilliseconds is < 100 or > 15_000)
            {
                failures.Add("Caching:Redis:HealthCheckTimeoutMilliseconds must be between 100 and 15000.");
            }
        }

        foreach (var (policyName, policy) in options.Policies)
        {
            if (string.IsNullOrWhiteSpace(policyName))
            {
                failures.Add("Caching:Policies contains an empty policy name.");
                continue;
            }

            if (policy is null)
            {
                failures.Add($"Caching:Policies:{policyName} must not be null.");
                continue;
            }

            if (policy.DistributedExpiration <= TimeSpan.Zero)
            {
                failures.Add($"Caching:Policies:{policyName}:DistributedExpiration must be greater than zero.");
            }

            var effectiveLocal = policy.LocalExpiration ?? options.DefaultLocalExpiration;
            if (effectiveLocal <= TimeSpan.Zero)
            {
                failures.Add($"Caching:Policies:{policyName}:LocalExpiration must be greater than zero.");
            }

            if (effectiveLocal >= policy.DistributedExpiration)
            {
                failures.Add(
                    $"Caching:Policies:{policyName}:LocalExpiration ({effectiveLocal}) must be strictly shorter than DistributedExpiration ({policy.DistributedExpiration}).");
            }
        }

        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
