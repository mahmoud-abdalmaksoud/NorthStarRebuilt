using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using NorthStarRebuilt.HealthChecks;

namespace NorthStarRebuilt.Http;

public sealed class HealthCheckOpenApiDocumentTransformer : IOpenApiDocumentTransformer
{
    public const string ApiTitle = "E-Commerce API";
    public const string ApiVersion = "v1";
    public const string ApiDescription = "API for managing products, customers, orders and payments.";
    public const string HealthPath = DependencyInjection.HealthEndpointPath;
    public const string HealthTagName = "Health";
    public const string HealthOperationSummary = "Get API Health Status";
    public const string HealthOperationDescription = "Checks the health of the API and its dependencies.";
    public const string HealthyOrDegradedResponseDescription = "API and dependencies are healthy or degraded.";
    public const string UnhealthyResponseDescription = "One or more monitored dependencies are unhealthy.";

    public Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        document.Info ??= new OpenApiInfo();
        document.Info.Title = ApiTitle;
        document.Info.Version = ApiVersion;
        document.Info.Description = ApiDescription;

        document.Tags ??= new HashSet<OpenApiTag>();
        if (!document.Tags.Any(tag => string.Equals(tag.Name, HealthTagName, StringComparison.Ordinal)))
        {
            document.Tags.Add(new OpenApiTag { Name = HealthTagName });
        }

        document.Paths ??= new OpenApiPaths();
        var pathItem = GetOrCreateHealthPathItem(document.Paths);

        pathItem.Operations ??= new Dictionary<HttpMethod, OpenApiOperation>();
        if (!pathItem.Operations.TryGetValue(HttpMethod.Get, out var getOperation))
        {
            getOperation = new OpenApiOperation();
            pathItem.Operations[HttpMethod.Get] = getOperation;
        }

        getOperation.Summary = HealthOperationSummary;
        getOperation.Description = HealthOperationDescription;

        getOperation.Tags ??= new HashSet<OpenApiTagReference>();
        if (!getOperation.Tags.Any(tag => string.Equals(tag.Name, HealthTagName, StringComparison.Ordinal)))
        {
            getOperation.Tags.Add(new OpenApiTagReference(HealthTagName, document));
        }

        getOperation.Responses ??= new OpenApiResponses();
        SetResponseDescription(getOperation.Responses, "200", HealthyOrDegradedResponseDescription);
        SetResponseDescription(getOperation.Responses, "503", UnhealthyResponseDescription);

        return Task.CompletedTask;
    }

    private static OpenApiPathItem GetOrCreateHealthPathItem(OpenApiPaths paths)
    {
        if (!paths.TryGetValue(HealthPath, out var existingPathItem))
        {
            var created = new OpenApiPathItem();
            paths[HealthPath] = created;
            return created;
        }

        if (existingPathItem is OpenApiPathItem mutablePathItem)
        {
            return mutablePathItem;
        }

        var copy = new OpenApiPathItem
        {
            Summary = existingPathItem.Summary,
            Description = existingPathItem.Description,
            Operations = existingPathItem.Operations is null
                ? new Dictionary<HttpMethod, OpenApiOperation>()
                : new Dictionary<HttpMethod, OpenApiOperation>(existingPathItem.Operations),
            Parameters = existingPathItem.Parameters?.ToList(),
            Servers = existingPathItem.Servers?.ToList()
        };
        paths[HealthPath] = copy;
        return copy;
    }

    private static void SetResponseDescription(OpenApiResponses responses, string statusCode, string description)
    {
        if (responses.TryGetValue(statusCode, out var existing) && existing is OpenApiResponse mutableResponse)
        {
            mutableResponse.Description = description;
        }
        else
        {
            responses[statusCode] = new OpenApiResponse { Description = description };
        }
    }
}
