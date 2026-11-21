using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace NorthStar.Api.Catalog;

public static class DependencyInjection
{
    public static IMvcBuilder AddCatalogApi(this IMvcBuilder builder)
    {
        builder.AddApplicationPart(typeof(CatalogApiAssemblyMarker).Assembly);
        builder.AddJsonOptions(options => ConfigureJson(options.JsonSerializerOptions));
        builder.Services.ConfigureHttpJsonOptions(options => ConfigureJson(options.SerializerOptions));
        return builder;
    }

    private static void ConfigureJson(JsonSerializerOptions options) =>
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
}
