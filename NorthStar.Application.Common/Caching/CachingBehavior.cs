using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace NorthStar.Application.Common.Caching;

public static class ApplicationCachingExtensions
{
    /// <summary>
    /// Registers <see cref="CachingBehavior{TRequest, TResponse}"/> once across all modular monolith contexts.
    /// Must be registered after <see cref="ApplicationValidationExtensions.AddApplicationValidationBehavior"/>
    /// so invalid queries fail validation before touching the cache.
    /// </summary>
    public static IServiceCollection AddApplicationCachingBehavior(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IApplicationCache>(NullApplicationCache.Instance);
        services.TryAddEnumerable(ServiceDescriptor.Transient(typeof(IPipelineBehavior<,>), typeof(CachingBehavior<,>)));
        return services;
    }
}

public sealed class CachingBehavior<TRequest, TResponse>(IApplicationCache? cache = null)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : ICacheableQuery
    where TResponse : ICacheableResult<TResponse>
{
    private readonly IApplicationCache _cache = cache ?? NullApplicationCache.Instance;

    public Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var context = new CacheExecutionContext(
            request.CacheModule,
            request.CacheOperation,
            request.CachePolicy,
            request.CacheKey,
            request.CacheTags,
            request.BypassCache);

        return TResponse.GetOrCreateCachedAsync(_cache, context, ct => next(ct), cancellationToken);
    }
}
