using StackExchange.Redis;

namespace NorthStar.Infrastructure.Caching.Redis;

/// <summary>
/// Manages a single lazily initialized, properly disposed <see cref="IConnectionMultiplexer"/> shared
/// between <see cref="Microsoft.Extensions.Caching.StackExchangeRedis.RedisCache"/> and the Redis health check.
/// </summary>
internal interface IRedisConnectionProvider : IAsyncDisposable, IDisposable
{
    bool IsConfigured { get; }
    Task<IConnectionMultiplexer> GetMultiplexerAsync(CancellationToken cancellationToken = default);
}

internal sealed class RedisConnectionProvider : IRedisConnectionProvider
{
    private readonly ConfigurationOptions? _configurationOptions;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnectionMultiplexer? _multiplexer;
    private bool _disposed;

    public RedisConnectionProvider(ConfigurationOptions? configurationOptions)
    {
        _configurationOptions = configurationOptions;
    }

    public bool IsConfigured => _configurationOptions is not null;

    public async Task<IConnectionMultiplexer> GetMultiplexerAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_configurationOptions is null)
        {
            throw new InvalidOperationException("Redis connection is not configured.");
        }

        if (_multiplexer is not null)
        {
            return _multiplexer;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_multiplexer is null)
            {
                // Clone ConfigurationOptions because ConnectAsync may mutate resolved endpoints.
                _multiplexer = await ConnectionMultiplexer.ConnectAsync(_configurationOptions.Clone());
            }

            return _multiplexer;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        if (_multiplexer is not null)
        {
            await _multiplexer.DisposeAsync();
            _multiplexer = null;
        }

        _gate.Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _multiplexer?.Dispose();
        _multiplexer = null;
        _gate.Dispose();
    }
}
