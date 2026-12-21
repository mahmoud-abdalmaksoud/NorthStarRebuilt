using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Caching;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Common.Caching;

namespace NorthStar.Application.Catalog;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(typeof(ILogger<>), typeof(NullLogger<>));
        services.AddMediatR(configuration =>
            configuration.RegisterServicesFromAssemblyContaining<CreateProduct>());
        services.AddApplicationValidationBehavior();
        services.AddApplicationCachingBehavior();
        services.AddValidatorsFromAssemblyContaining<CreateProductValidator>();
        services.TryAddSingleton<ICatalogCacheInvalidator, CatalogCacheInvalidator>();
        services.TryAddSingleton<Abstractions.IProductSearchSynchronizer>(Abstractions.NullProductSearchSynchronizer.Instance);
        services.AddScoped<ProductCommandExecutor>();
        services.AddScoped<CatalogLookupCommandExecutor>();
        services.AddScoped<SkuAvailability>();
        services.AddScoped<CatalogAssignments>();
        return services;
    }
}
