using NorthStar.Api.Common;
using NorthStarRebuilt.Http;

namespace NorthStarRebuilt.Startup;

internal static class WebApiServiceExtensions
{
    internal static IServiceCollection AddNorthStarWebApi(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddResponseCaching();

        var jsonMaxDepth = Math.Clamp(
            configuration.GetValue("Security:RequestLimits:JsonMaxDepth", 32),
            8,
            64);

        services.AddControllers()
            .AddJsonOptions(options => options.JsonSerializerOptions.MaxDepth = jsonMaxDepth)
            .AddNorthStarModuleApis()
            .ConfigureApiBehaviorOptions(options =>
                options.InvalidModelStateResponseFactory = ApiHttpErrors.FromModelState);

        services.AddProblemDetails(options =>
            options.CustomizeProblemDetails = context => ApiHttpErrors.Enrich(context.HttpContext, context.ProblemDetails));
        services.AddExceptionHandler<ApiExceptionHandler>();

        return services;
    }

    internal static IServiceCollection AddOpenApiDocumentation(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddOpenApi("v1", options => options
            .AddDocumentTransformer<HealthCheckOpenApiDocumentTransformer>()
            .AddDocumentTransformer<BearerOpenApiTransformer>()
            .AddOperationTransformer<BearerOpenApiTransformer>()
            .AddOperationTransformer<CatalogOperationTransformer>());

        return services;
    }
}
