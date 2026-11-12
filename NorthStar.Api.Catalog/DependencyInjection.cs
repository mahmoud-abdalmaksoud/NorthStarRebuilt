using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Http;

namespace NorthStar.Api.Catalog;

public static class DependencyInjection
{
    public static IMvcBuilder AddCatalogApi(this IMvcBuilder builder)
    {
        builder.AddApplicationPart(typeof(CatalogApiAssemblyMarker).Assembly);
        builder.ConfigureApiBehaviorOptions(options =>
            options.InvalidModelStateResponseFactory = CatalogHttpErrors.FromModelState);
        builder.AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));
        builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));
        return builder;
    }

    private static void ConfigureJson(JsonSerializerOptions options) =>
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
}
