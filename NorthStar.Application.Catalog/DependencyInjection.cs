using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;

namespace NorthStar.Application.Catalog;

public static class DependencyInjection
{
    public static IServiceCollection AddCatalogApplication(this IServiceCollection services)
    {
        services.AddMediatR(configuration =>
        {
            configuration.RegisterServicesFromAssemblyContaining<CreateProduct>();
            configuration.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });
        services.AddValidatorsFromAssemblyContaining<CreateProductValidator>();
        services.AddScoped<ProductCommandExecutor>();
        services.AddScoped<CatalogLookupCommandExecutor>();
        services.AddScoped<SkuAvailability>();
        services.AddScoped<CatalogAssignments>();
        return services;
    }
}
