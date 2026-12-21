using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using NorthStar.Api.Catalog.Http;

namespace NorthStarRebuilt.Http;

internal sealed class CatalogOperationTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken cancellationToken)
    {
        if (context.Description.ActionDescriptor.EndpointMetadata.OfType<ProductEtagAttribute>().Any() &&
            operation.Responses is not null)
        {
            foreach (var response in operation.Responses.Where(pair => pair.Key.StartsWith('2')).Select(pair => pair.Value).OfType<OpenApiResponse>())
            {
                response.Headers ??= new Dictionary<string, IOpenApiHeader>();
                response.Headers["ETag"] = new OpenApiHeader
                {
                    Description = "Quoted strong product version. Supply this unchanged as If-Match on subsequent mutations.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                };
            }
        }
        return Task.CompletedTask;
    }
}
