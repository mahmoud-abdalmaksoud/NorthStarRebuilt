using System.Net;
using System.Text.Json;
using Microsoft.OpenApi;
using NorthStarRebuilt.Http;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

public sealed class HealthOpenApiFixture : IAsyncLifetime
{
    internal const string ConnectionWithSecret =
        "Server=127.0.0.1,1;Database=OpenApiHealthTests;User ID=openapi-user;Password=openapi-secret-do-not-expose;Connect Timeout=1;ConnectRetryCount=0;TrustServerCertificate=True";

    internal CatalogApiFactory DevelopmentFactory { get; } = new(
        ConnectionWithSecret,
        environment: "Development",
        relaxRateLimiting: true,
        defaultRequestTimeoutSeconds: 60);

    internal CatalogApiFactory ProductionFactory { get; } = new(
        ConnectionWithSecret,
        environment: "Production",
        relaxRateLimiting: true);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await DevelopmentFactory.DisposeAsync();
        await ProductionFactory.DisposeAsync();
    }
}

public sealed class HealthOpenApiDocumentTests(HealthOpenApiFixture fixture) : IClassFixture<HealthOpenApiFixture>
{
    [Fact]
    public async Task OpenApi_document_includes_api_info_and_anonymous_health_endpoint_without_overwriting_existing_paths()
    {
        using var client = fixture.DevelopmentFactory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");
        var rawJson = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("openapi-secret-do-not-expose", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("openapi-user", rawJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ConnectionStrings", rawJson, StringComparison.OrdinalIgnoreCase);

        using var document = JsonDocument.Parse(rawJson);
        var root = document.RootElement;

        var info = root.GetProperty("info");
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.ApiTitle, info.GetProperty("title").GetString());
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.ApiVersion, info.GetProperty("version").GetString());
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.ApiDescription, info.GetProperty("description").GetString());

        Assert.Contains(
            root.GetProperty("tags").EnumerateArray(),
            tag => tag.GetProperty("name").GetString() == HealthCheckOpenApiDocumentTransformer.HealthTagName);

        var paths = root.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/health", out var healthPath));
        Assert.True(healthPath.TryGetProperty("get", out var getOperation));

        Assert.Equal(
            HealthCheckOpenApiDocumentTransformer.HealthOperationSummary,
            getOperation.GetProperty("summary").GetString());
        Assert.Equal(
            HealthCheckOpenApiDocumentTransformer.HealthOperationDescription,
            getOperation.GetProperty("description").GetString());

        var tags = getOperation.GetProperty("tags").EnumerateArray().Select(tag => tag.GetString()).ToArray();
        Assert.Contains(HealthCheckOpenApiDocumentTransformer.HealthTagName, tags);

        Assert.False(getOperation.TryGetProperty("security", out _));

        var responses = getOperation.GetProperty("responses");
        Assert.Equal(
            HealthCheckOpenApiDocumentTransformer.HealthyOrDegradedResponseDescription,
            responses.GetProperty("200").GetProperty("description").GetString());
        Assert.Equal(
            HealthCheckOpenApiDocumentTransformer.UnhealthyResponseDescription,
            responses.GetProperty("503").GetProperty("description").GetString());

        // Existing module paths and Bearer security scheme remain intact.
        Assert.True(paths.TryGetProperty("/api/catalog/products", out _));
        Assert.True(paths.TryGetProperty("/api/auth/login", out _));
        Assert.True(paths.TryGetProperty("/api/cart", out _));
        Assert.True(paths.TryGetProperty("/api/wishlist", out _));
        Assert.True(root.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task Swagger_ui_remains_functional_in_development_and_openapi_is_hidden_in_production()
    {
        using var devClient = fixture.DevelopmentFactory.CreateClient();
        using var swaggerResponse = await devClient.GetAsync("/swagger/index.html");
        using var swaggerScriptResponse = await devClient.GetAsync("/swagger/index.js");
        var swaggerScript = await swaggerScriptResponse.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, swaggerResponse.StatusCode);
        Assert.Equal(HttpStatusCode.OK, swaggerScriptResponse.StatusCode);
        Assert.Contains("/openapi/v1.json", swaggerScript, StringComparison.Ordinal);

        using var prodClient = fixture.ProductionFactory.CreateClient();
        using var prodOpenApi = await prodClient.GetAsync("/openapi/v1.json");
        using var prodSwagger = await prodClient.GetAsync("/swagger/index.html");

        Assert.Equal(HttpStatusCode.NotFound, prodOpenApi.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, prodSwagger.StatusCode);
    }

    [Fact]
    public async Task Transformer_preserves_existing_path_operations_and_unrelated_get_metadata()
    {
        var document = new OpenApiDocument
        {
            Paths = new OpenApiPaths
            {
                ["/api/existing"] = new OpenApiPathItem
                {
                    Operations = new Dictionary<HttpMethod, OpenApiOperation>
                    {
                        [HttpMethod.Get] = new OpenApiOperation { Summary = "Existing endpoint" }
                    }
                },
                ["/api/health"] = new OpenApiPathItem
                {
                    Operations = new Dictionary<HttpMethod, OpenApiOperation>
                    {
                        [HttpMethod.Head] = new OpenApiOperation { Summary = "Existing HEAD probe" },
                        [HttpMethod.Get] = new OpenApiOperation
                        {
                            OperationId = "CustomHealthCheckId",
                            Responses = new OpenApiResponses
                            {
                                ["429"] = new OpenApiResponse { Description = "Rate limited" }
                            }
                        }
                    }
                }
            }
        };

        var transformer = new HealthCheckOpenApiDocumentTransformer();
        await transformer.TransformAsync(document, context: null!, CancellationToken.None);

        Assert.True(document.Paths.ContainsKey("/api/existing"));
        var healthPath = Assert.IsType<OpenApiPathItem>(document.Paths["/api/health"]);
        Assert.NotNull(healthPath.Operations);
        Assert.True(healthPath.Operations.ContainsKey(HttpMethod.Head));
        Assert.Equal("Existing HEAD probe", healthPath.Operations[HttpMethod.Head].Summary);

        var getOperation = healthPath.Operations[HttpMethod.Get];
        Assert.Equal("CustomHealthCheckId", getOperation.OperationId);
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.HealthOperationSummary, getOperation.Summary);
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.HealthOperationDescription, getOperation.Description);
        Assert.NotNull(getOperation.Responses);
        Assert.True(getOperation.Responses.ContainsKey("429"));
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.HealthyOrDegradedResponseDescription, getOperation.Responses["200"].Description);
        Assert.Equal(HealthCheckOpenApiDocumentTransformer.UnhealthyResponseDescription, getOperation.Responses["503"].Description);
    }
}
