using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Catalog.Products.Commands;
using NorthStar.Application.Catalog.Products.Queries;
using Xunit;

namespace NorthStar.Api.Catalog.Tests;

[CollectionDefinition(Name)]
public sealed class CatalogContractCollection : ICollectionFixture<HttpContractFixture>
{
    public const string Name = "CatalogContract";
}

public sealed class HttpContractFixture : IAsyncLifetime
{
    internal RecordingSender Sender { get; } = new();
    internal RecordingSender DevelopmentSender { get; } = new();
    internal CatalogApiFactory Factory { get; }
    internal CatalogApiFactory DevelopmentFactory { get; }

    public HttpContractFixture()
    {
        Factory = new CatalogApiFactory(sender: Sender, relaxRateLimiting: true);
        DevelopmentFactory = new CatalogApiFactory(sender: DevelopmentSender, environment: "Development", relaxRateLimiting: true);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await DevelopmentFactory.DisposeAsync();
    }
}

[Collection(CatalogContractCollection.Name)]
public sealed class HttpContractTests(HttpContractFixture fixture)
{
    private static readonly Guid Id = RecordingSender.ProductId;
    private static readonly Guid ChildId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ImageId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private const string Version = RecordingSender.Version;
    private const string Admin = "/api/catalog/admin/products";
    private static string Product => $"{Admin}/{Id}";
    private static string Variant => $"{Product}/variants/{ChildId}";
    private static string Image => $"{Product}/images/{ImageId}";

    public static IEnumerable<object[]> Routes()
    {
        var search = new ProductSearch(2, 5, "coat", ChildId, ImageId, true, ProductSort.Name, false);
        const string filters = "?page=2&pageSize=5&search=coat&brandId=22222222-2222-2222-2222-222222222222&categoryId=33333333-3333-3333-3333-333333333333&isFeatured=true&sort=name&descending=false";
        yield return Row("GET", "/api/catalog/products" + filters, null, new BrowseProducts(search));
        yield return Row("GET", "/api/catalog/products?pageSize=4&sort=AverageRating&descending=true", null,
            new BrowseProducts(new(PageSize: 4, Sort: ProductSort.AverageRating)));
        yield return Row("GET", $"/api/catalog/products/{Id}", null, new GetProduct(Id), etag: true);
        yield return Row("GET", $"/api/catalog/products/{Id}/reviews?page=3&pageSize=7", null, new ListProductReviews(Id, 3, 7));
        yield return Row("GET", Admin + filters + "&isActive=false", null, new ListAdminProducts(search, false));
        yield return Row("GET", Product, null, new GetAdminProduct(Id), etag: true);
        yield return Row("GET", Product + "/reviews?page=3&pageSize=7", null, new ListAdminProductReviews(Id, 3, 7));
        yield return Row("GET", Admin + "/deleted" + filters, null, new ListDeletedProducts(search));
        yield return Row("GET", $"{Admin}/deleted/{Id}", null, new GetDeletedProduct(Id), etag: true);
        yield return Row("GET", $"{Admin}/deleted/{Id}/reviews?page=3&pageSize=7", null, new ListDeletedProductReviews(Id, 3, 7));
        yield return Row("GET", "/api/catalog/brands", null, new ListBrands());
        yield return Row("GET", "/api/catalog/categories", null, new ListCategories());
        var fields = new { name = "Coat", description = "Warm", sku = "COAT", basePrice = 100m, discountPrice = 80m, isFeatured = true, brandId = ChildId, categoryId = ImageId };
        yield return Row("POST", Admin, fields, new CreateProduct("Coat", "Warm", "COAT", 100, 80, true, ChildId, ImageId), 201, true);
        yield return Row("PUT", Product, fields, new UpdateProduct(Id, Version, "Coat", "Warm", "COAT", 100, 80, true, ChildId, ImageId));
        yield return Row("PUT", Product + "/status", new { isActive = true }, new ActivateProduct(Id, Version));
        yield return Row("PUT", Product + "/status", new { isActive = false }, new DeactivateProduct(Id, Version));
        yield return Row("DELETE", Product, null, new SoftDeleteProduct(Id, Version));
        yield return Row("POST", $"{Admin}/deleted/{Id}/restore", null, new RestoreProduct(Id, Version));
        yield return Row("POST", Product + "/variants", new { size = "L", color = "Blue", variantSKU = "COAT-L", stockQuantity = 5, priceOverride = 120m },
            new AddVariant(Id, Version, "L", "Blue", "COAT-L", 5, 120));
        yield return Row("PUT", Variant, new { size = "XL", color = "Red", variantSKU = "COAT-XL", priceOverride = 130m },
            new UpdateVariant(Id, Version, ChildId, "XL", "Red", "COAT-XL", 130));
        yield return Row("DELETE", Variant, null, new RemoveVariant(Id, Version, ChildId));
        yield return Row("PUT", Variant + "/status", new { isActive = false }, new SetVariantActive(Id, Version, ChildId, false));
        yield return Row("POST", Variant + "/stock/restock", new { quantity = 4 }, new RestockVariant(Id, Version, ChildId, 4));
        yield return Row("POST", Variant + "/stock/reduce", new { quantity = 2 }, new ReduceVariantStock(Id, Version, ChildId, 2));
        yield return Row("PUT", Variant + $"/images/{ImageId}", null, new AssignVariantImage(Id, Version, ChildId, ImageId));
        yield return Row("DELETE", Variant + $"/images/{ImageId}", null, new RemoveVariantImage(Id, Version, ChildId, ImageId));
        yield return Row("POST", Product + "/images", new { imageUrl = "https://example.com/coat.jpg", sortOrder = 2, makePrimary = true },
            new AddProductImage(Id, Version, "https://example.com/coat.jpg", 2, true));
        yield return Row("PUT", Image, new { imageUrl = "https://example.com/new.jpg", sortOrder = 3 },
            new UpdateProductImage(Id, Version, ImageId, "https://example.com/new.jpg", 3));
        yield return Row("DELETE", Image, null, new RemoveProductImage(Id, Version, ImageId));
        yield return Row("PUT", Image + "/primary", null, new SetPrimaryProductImage(Id, Version, ImageId));
        yield return Row("DELETE", Product + $"/reviews/{ChildId}", null, new RemoveProductReview(Id, Version, ChildId));
        yield return Row("POST", Product + "/reviews", new { userId = "seed-demo", rating = 4, comment = "Comfortable" },
            new AddProductReview(Id, Version, "seed-demo", 4, "Comfortable"));
    }

    private static object[] Row(string method, string path, object? body, object expected, int status = 200, bool etag = false) =>
        [method, path, body!, expected, status, etag || method != "GET"];

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Routes_dispatch_existing_contracts_and_return_unwrapped_results(
        string method, string path, object? body, object expected, int status, bool etag)
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = path.StartsWith("/api/catalog/admin", StringComparison.Ordinal) ? factory.CreateAdminClient() : factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (method != "GET" && !(method == "POST" && path == Admin))
            request.Headers.TryAddWithoutValidation("If-Match", "\"" + Version + "\"");
        using var response = await client.SendAsync(request);
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(expected, sender.LastRequest);
        Assert.True(sender.LastCancellation.CanBeCanceled);
        Assert.Equal(etag ? "\"" + Version + "\"" : null, response.Headers.ETag?.ToString());
        var json = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("isSuccess", json);
        Assert.DoesNotContain("errors", json);
        if (status == 201) Assert.EndsWith(Product, response.Headers.Location?.ToString());
    }

    [Theory]
    [InlineData(null, 428)]
    [InlineData("", 428)]
    [InlineData(" ", 428)]
    [InlineData("*", 400)]
    [InlineData("W/\"AAAAAAAAAAE=\"", 400)]
    [InlineData("AAAAAAAAAAE=", 400)]
    [InlineData("\"abc\"", 400)]
    [InlineData("\"YWJj\"", 400)]
    [InlineData("\"AAAAAAAAAAE=\", \"AAAAAAAAAAI=\"", 400)]
    public async Task Invalid_preconditions_short_circuit_before_body_binding_or_dispatch(string? header, int status)
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, Product)
        {
            Content = new StringContent("{invalid", Encoding.UTF8, "application/json")
        };
        if (header is not null) request.Headers.TryAddWithoutValidation("If-Match", header);
        using var response = await client.SendAsync(request);
        await AssertProblem(response, status);
        Assert.Null(sender.LastRequest);
    }

    [Fact]
    public async Task Multiple_header_values_are_rejected()
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, Product);
        request.Headers.TryAddWithoutValidation("If-Match", ["\"AAAAAAAAAAE=\"", "\"AAAAAAAAAAI=\""]);
        using var response = await client.SendAsync(request);
        await AssertProblem(response, 400);
        Assert.Null(sender.LastRequest);
    }

    [Theory]
    [InlineData(ErrorKind.Validation, "catalog.validation", 400)]
    [InlineData(ErrorKind.NotFound, "catalog.not_found", 404)]
    [InlineData(ErrorKind.Conflict, "catalog.concurrency", 412)]
    [InlineData(ErrorKind.Conflict, "catalog.product_sku_taken", 409)]
    public async Task Application_failures_become_problem_details(ErrorKind kind, string code, int status)
    {
        var sender = fixture.Sender;
        sender.Reset((_, _) => Task.FromResult<object>(Result<ProductMutationResult>.Failure(new Error(code, "Rejected", kind, "SKU"))));
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var request = new HttpRequestMessage(HttpMethod.Delete, Product);
        request.Headers.TryAddWithoutValidation("If-Match", "\"" + Version + "\"");
        using var response = await client.SendAsync(request);
        var problem = await AssertProblem(response, status);
        Assert.Equal(code, problem.GetProperty("errors")[0].GetProperty("code").GetString());
        Assert.Equal("sku", problem.GetProperty("errors")[0].GetProperty("field").GetString());
        Assert.Null(response.Headers.ETag);
    }

    [Theory]
    [InlineData("GET", "/api/catalog/products?page=abc", null)]
    [InlineData("GET", "/api/catalog/products?sort=unknown", null)]
    [InlineData("GET", "/api/catalog/products?brandId=abc", null)]
    [InlineData("POST", Admin, "{invalid")]
    [InlineData("POST", Admin, "{}")]
    [InlineData("POST", Admin, "{\"name\":\"Coat\",\"sku\":\"COAT\",\"basePrice\":\"bad\"}")]
    [InlineData("PUT", "/api/catalog/admin/products/11111111-1111-1111-1111-111111111111/status", "{}")]
    public async Task Binding_errors_use_the_same_problem_shape(string method, string path, string? body)
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = path.StartsWith("/api/catalog/admin", StringComparison.Ordinal) ? factory.CreateAdminClient() : factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("If-Match", "\"" + Version + "\"");
        using var response = await client.SendAsync(request);
        await AssertProblem(response, 400);
        Assert.Null(sender.LastRequest);
    }

    [Fact]
    public async Task Unexpected_failures_hide_details_even_in_development()
    {
        var sender = fixture.DevelopmentSender;
        sender.Reset((_, _) => throw new InvalidOperationException("secret SQL connection details"));
        var factory = fixture.DevelopmentFactory;
        using var client = factory.CreateAdminClient();
        using var response = await client.GetAsync(Product);
        await AssertProblem(response, 500);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("secret", body);
        Assert.DoesNotContain("InvalidOperationException", body);
    }

    [Fact]
    public async Task Client_cancellation_reaches_the_dispatcher()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sender = fixture.Sender;
        sender.Reset(async (_, token) =>
        {
            entered.SetResult();
            try { await Task.Delay(Timeout.Infinite, token); }
            catch (OperationCanceledException) { aborted.SetResult(); throw; }
            throw new InvalidOperationException();
        });
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var cancellation = new CancellationTokenSource();
        var response = client.GetAsync(Product, cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await response);
        await aborted.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("/does-not-exist", 404)]
    [InlineData("/api/catalog/products/not-a-guid", 404)]
    public async Task Unmatched_routes_use_problem_details(string path, int status)
    {
        fixture.Sender.Reset();
        using var client = fixture.Factory.CreateClient();
        using var response = await client.GetAsync(path);
        await AssertProblem(response, status);
    }

    [Fact]
    public void Missing_connection_configuration_fails_clearly()
    {
        using var factory = new CatalogApiFactory(connectionString: "", sender: new RecordingSender());
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("ConnectionStrings:Catalog", error.Message);
    }

    [Fact]
    public async Task Unsupported_methods_and_content_types_use_problem_details()
    {
        var sender = fixture.Sender;
        sender.Reset();
        var factory = fixture.Factory;
        using var client = factory.CreateAdminClient();
        using var unsupportedMethod = await client.PostAsync("/api/catalog/products", null);
        await AssertProblem(unsupportedMethod, 405);
        using var unsupportedContent = await client.PostAsync(Admin, new StringContent("not JSON"));
        await AssertProblem(unsupportedContent, 415);
        Assert.Null(sender.LastRequest);
    }

    [Fact]
    public async Task Root_is_preserved_and_documentation_is_development_only()
    {
        fixture.Sender.Reset();
        using var client = fixture.Factory.CreateClient();
        Assert.Equal("Hello World!", await client.GetStringAsync("/"));
        using var document = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.NotFound, document.StatusCode);
        using var ui = await client.GetAsync("/swagger");
        Assert.Equal(HttpStatusCode.NotFound, ui.StatusCode);

        fixture.DevelopmentSender.Reset();
        using var developmentClient = fixture.DevelopmentFactory.CreateClient();
        using var swagger = await developmentClient.GetAsync("/swagger/index.html");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        var api = await developmentClient.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var paths = api.GetProperty("paths");
        var methods = new[] { "get", "post", "put", "delete" };
        var operations = paths.EnumerateObject().SelectMany(path =>
            path.Value.EnumerateObject().Where(operation => methods.Contains(operation.Name)).Select(operation => (path.Name, Operation: operation))).ToList();
        Assert.Equal(40, operations.Count(operation => operation.Name.StartsWith("/api/catalog", StringComparison.Ordinal)));
        foreach (var (path, operation) in operations.Where(operation => operation.Name.StartsWith("/api/catalog", StringComparison.Ordinal)))
        {
            if (operation.Name == "get") continue;
            if (path is "/api/catalog/admin/brands" or "/api/catalog/admin/products/reindex")
            {
                if (path is "/api/catalog/admin/brands")
                {
                    var created = operation.Value.GetProperty("responses").GetProperty("201");
                    Assert.False(created.TryGetProperty("headers", out var headers) && headers.TryGetProperty("ETag", out _));
                }
                Assert.False(operation.Value.TryGetProperty("parameters", out var parameters) &&
                    parameters.EnumerateArray().Any(parameter => parameter.GetProperty("name").GetString() == "If-Match"));
                continue;
            }
            if (path is "/api/catalog/admin/categories" || path.StartsWith("/api/catalog/admin/categories/", StringComparison.Ordinal)) continue;
            var status = operation.Name == "post" && path == Admin ? "201" : "200";
            Assert.True(operation.Value.GetProperty("responses").GetProperty(status).GetProperty("headers").TryGetProperty("ETag", out _));
            if (path == Admin && operation.Name == "post") continue;
            var header = operation.Value.GetProperty("parameters").EnumerateArray().Single(parameter => parameter.GetProperty("name").GetString() == "If-Match");
            Assert.True(header.GetProperty("required").GetBoolean());
        }
        Assert.True(api.GetProperty("components").GetProperty("schemas").TryGetProperty("ProductDetailsDto", out _));
    }

    internal static async Task<JsonElement> AssertProblem(HttpResponseMessage response, int status)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, problem.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("traceId").GetString()));
        Assert.NotEmpty(problem.GetProperty("errors").EnumerateArray());
        return problem;
    }
}

