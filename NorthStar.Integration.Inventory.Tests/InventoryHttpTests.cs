using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Application.Auth;
using NorthStar.Application.Auth.Abstractions;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Domain.Inventory.Enums;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Infrastructure.Inventory;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Integration.Inventory.Tests;

public sealed class InventoryHttpFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private CatalogApiFactory? _factory;
    private bool _schemaMigrated;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal CatalogApiFactory Factory =>
        _factory ?? throw new InvalidOperationException("Inventory API factory is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        _factory = new CatalogApiFactory(_database.ConnectionString, relaxRateLimiting: true);
        await EnsureAllMigratedAsync();
    }

    private async Task EnsureAllMigratedAsync()
    {
        if (_schemaMigrated)
            return;

        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        _schemaMigrated = true;
    }

    internal async Task<SqlServerTestDatabase> ResetToEmptySchemaAsync()
    {
        await Database.ResetSchemaAsync();
        _schemaMigrated = false;
        return Database;
    }

    internal async Task<CatalogApiFactory> ResetAndGetFactoryAsync()
    {
        await EnsureAllMigratedAsync();
        await Database.ResetDataAsync();
        if (Factory.Services.GetService<IMemoryCache>() is MemoryCache memoryCache)
            memoryCache.Clear();
        return Factory;
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
            await _factory.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

public sealed class InventoryHttpTests(InventoryHttpFixture shared) : IClassFixture<InventoryHttpFixture>
{
    private const string ProductsPath = "/api/catalog/admin/products";
    private const string WarehousesPath = "/api/warehouses";
    private const string InventoryPath = "/api/inventory";
    private const string ReservationsPath = "/api/inventory/reservations";
    private static readonly JsonSerializerOptions ApiJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [SqlServerFact]
    public async Task Development_initialization_applies_the_inventory_migration()
    {
        var database = await shared.ResetToEmptySchemaAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", database.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-inventory"
        ]);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = database.ConnectionString })
            .Build();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddCatalogInfrastructure(config)
            .AddInventoryInfrastructure(database.ConnectionString)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        Assert.Equal(inventory.Database.GetMigrations(), await inventory.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await inventory.Warehouses.ToListAsync());

        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        Assert.Empty(await catalog.Database.GetAppliedMigrationsAsync());
    }

    [SqlServerFact]
    public async Task End_to_end_http_workflow_enforces_authorization_and_problem_details()
    {
        var factory = await shared.ResetAndGetFactoryAsync();

        using var anonymous = factory.CreateClient();
        using var customer = CreateCustomerClient(factory, "customer-1");
        using var admin = factory.CreateAdminClient();

        // Admin endpoints reject anonymous (401) and Customer (403) callers.
        using (var anonWarehouses = await anonymous.GetAsync(WarehousesPath))
            Assert.Equal(HttpStatusCode.Unauthorized, anonWarehouses.StatusCode);

        using (var custWarehouses = await customer.GetAsync(WarehousesPath))
            Assert.Equal(HttpStatusCode.Forbidden, custWarehouses.StatusCode);

        using (var custReceive = await customer.PostAsJsonAsync(InventoryPath + "/receive", new { }))
            Assert.Equal(HttpStatusCode.Forbidden, custReceive.StatusCode);

        // Create two warehouses (201 Created).
        using var wh1Resp = await admin.PostAsJsonAsync(WarehousesPath, new
        {
            code = "wh-cai",
            name = "Cairo Main",
            addressLine = "10 Nile St",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, wh1Resp.StatusCode);
        var wh1 = (await wh1Resp.Content.ReadFromJsonAsync<WarehouseDto>())!;
        Assert.Equal("WH-CAI", wh1.Code);

        using var wh2Resp = await admin.PostAsJsonAsync(WarehousesPath, new
        {
            code = "wh-alx",
            name = "Alexandria Hub",
            addressLine = "22 Corniche",
            city = "Alexandria",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, wh2Resp.StatusCode);
        var wh2 = (await wh2Resp.Content.ReadFromJsonAsync<WarehouseDto>())!;

        // Create a catalog product with a variant.
        using var prodResp = await admin.PostAsJsonAsync(ProductsPath, new
        {
            name = "Winter Coat",
            sku = "COAT-01",
            basePrice = 120m
        });
        Assert.Equal(HttpStatusCode.Created, prodResp.StatusCode);
        var productId = (await prodResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        var etag = prodResp.Headers.ETag!.ToString();

        using var addVariantReq = new HttpRequestMessage(HttpMethod.Post, $"{ProductsPath}/{productId}/variants")
        {
            Content = JsonContent.Create(new { size = "L", color = "Black", variantSKU = "COAT-01-L", stockQuantity = 0 })
        };
        addVariantReq.Headers.TryAddWithoutValidation("If-Match", etag);
        using var varResp = await admin.SendAsync(addVariantReq);
        Assert.Equal(HttpStatusCode.OK, varResp.StatusCode);
        var variantId = (await varResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ResourceId!.Value;

        // Receive 10 units into WH-CAI.
        using var receiveResp = await admin.PostAsJsonAsync(InventoryPath + "/receive", new
        {
            productId,
            productVariantId = variantId,
            warehouseId = wh1.Id,
            quantity = 10,
            reason = "Initial purchase receipt",
            lowStockThreshold = 4
        });
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);
        var received = (await receiveResp.Content.ReadFromJsonAsync<StockMutationResultDto>())!;
        Assert.Equal(10, received.AvailableQuantity);

        // Storefront availability endpoint is publicly accessible (anonymous 200 OK).
        using var availResp = await anonymous.GetAsync($"{InventoryPath}/{productId}/availability");
        Assert.Equal(HttpStatusCode.OK, availResp.StatusCode);
        var availability = (await availResp.Content.ReadFromJsonAsync<ProductAvailabilityDto>())!;
        Assert.True(availability.IsInStock);
        Assert.Equal(10, availability.TotalAvailable);

        // Transfer 3 units from WH-CAI to WH-ALX.
        using var transferResp = await admin.PostAsJsonAsync(InventoryPath + "/transfer", new
        {
            productId,
            productVariantId = variantId,
            sourceWarehouseId = wh1.Id,
            destinationWarehouseId = wh2.Id,
            quantity = 3,
            reason = "Regional stock distribution"
        });
        Assert.Equal(HttpStatusCode.OK, transferResp.StatusCode);
        var transfer = (await transferResp.Content.ReadFromJsonAsync<StockTransferResultDto>())!;
        Assert.Equal(7, transfer.SourceAvailableAfter);
        Assert.Equal(3, transfer.DestinationAvailableAfter);

        // Reserve 4 units for an order -> 201 Created.
        var orderId = Guid.NewGuid();
        using var reserveResp = await admin.PostAsJsonAsync(ReservationsPath, new
        {
            orderId,
            items = new[] { new { productId, productVariantId = variantId, quantity = 4, warehouseId = wh1.Id } },
            timeToLiveMinutes = 15
        });
        Assert.Equal(HttpStatusCode.Created, reserveResp.StatusCode);
        var reservation = (await reserveResp.Content.ReadFromJsonAsync<ReservationDto>(ApiJsonOptions))!;
        Assert.Equal(ReservationStatus.Active, reservation.Status);
        Assert.Equal("catalog-test-admin", reservation.CreatedBy);

        // Duplicate order reservation returns 409 Conflict ProblemDetails with code inventory.duplicate_reservation.
        using var dupResp = await admin.PostAsJsonAsync(ReservationsPath, new
        {
            orderId,
            items = new[] { new { productId, productVariantId = variantId, quantity = 1, warehouseId = wh1.Id } }
        });
        await AssertProblemCode(dupResp, HttpStatusCode.Conflict, "inventory.duplicate_reservation");

        // Fulfill reservation -> 200 OK, status = Fulfilled.
        using var fulfillResp = await admin.PostAsync($"{ReservationsPath}/{reservation.Id}/fulfill", null);
        Assert.Equal(HttpStatusCode.OK, fulfillResp.StatusCode);
        var fulfilled = (await fulfillResp.Content.ReadFromJsonAsync<ReservationDto>(ApiJsonOptions))!;
        Assert.Equal(ReservationStatus.Fulfilled, fulfilled.Status);

        // Releasing an already-fulfilled reservation returns 409 Conflict ProblemDetails.
        using var releaseAfterFulfill = await admin.PostAsJsonAsync(
            $"{ReservationsPath}/{reservation.Id}/release", new { reason = "Too late" });
        await AssertProblemCode(releaseAfterFulfill, HttpStatusCode.Conflict, "inventory.reservation_already_fulfilled");

        // Movements history records StockIn + TransferOut + TransferIn + Reservation + ReservationFulfillment = 5.
        using var movResp = await admin.GetAsync($"{InventoryPath}/{productId}/movements");
        Assert.Equal(HttpStatusCode.OK, movResp.StatusCode);
        var movements = (await movResp.Content.ReadFromJsonAsync<InventoryPagedResult<StockMovementDto>>(ApiJsonOptions))!;
        Assert.Equal(5, movements.TotalCount);
    }

    [SqlServerFact]
    public async Task Soft_deleting_catalog_product_releases_active_reservation_and_preserves_audit_history()
    {
        var factory = await shared.ResetAndGetFactoryAsync();

        using var admin = factory.CreateAdminClient();
        using var whResp = await admin.PostAsJsonAsync(WarehousesPath, new
        {
            code = "WH-INT",
            name = "Integration Hub",
            addressLine = "1 Integration Way",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, whResp.StatusCode);
        var warehouseId = (await whResp.Content.ReadFromJsonAsync<WarehouseDto>())!.Id;

        using var prodResp = await admin.PostAsJsonAsync(ProductsPath, new
        {
            name = "Discontinued Scarf",
            sku = "SCARF-01",
            basePrice = 30m
        });
        Assert.Equal(HttpStatusCode.Created, prodResp.StatusCode);
        var productId = (await prodResp.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        var etag = prodResp.Headers.ETag!.ToString();

        using var receiveResp = await admin.PostAsJsonAsync(InventoryPath + "/receive", new
        {
            productId,
            warehouseId,
            quantity = 10,
            reason = "Initial receipt"
        });
        Assert.Equal(HttpStatusCode.OK, receiveResp.StatusCode);

        var orderId = Guid.NewGuid();
        using var reserveResp = await admin.PostAsJsonAsync(ReservationsPath, new
        {
            orderId,
            items = new[] { new { productId, quantity = 4, warehouseId } }
        });
        Assert.Equal(HttpStatusCode.Created, reserveResp.StatusCode);
        var reservation = (await reserveResp.Content.ReadFromJsonAsync<ReservationDto>(ApiJsonOptions))!;

        // Soft-delete product in Catalog -> triggers ProductSoftDeletedIntegrationEvent -> Inventory releases reservation!
        using var deleteReq = new HttpRequestMessage(HttpMethod.Delete, $"{ProductsPath}/{productId}");
        deleteReq.Headers.TryAddWithoutValidation("If-Match", etag);
        using var deleteResp = await admin.SendAsync(deleteReq);
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);

        using var getResResp = await admin.GetAsync($"{ReservationsPath}/{reservation.Id}");
        Assert.Equal(HttpStatusCode.OK, getResResp.StatusCode);
        var updatedReservation = (await getResResp.Content.ReadFromJsonAsync<ReservationDto>(ApiJsonOptions))!;
        Assert.Equal(ReservationStatus.Released, updatedReservation.Status);

        using var stockResp = await admin.GetAsync($"{InventoryPath}/{productId}");
        Assert.Equal(HttpStatusCode.OK, stockResp.StatusCode);
        var stock = (await stockResp.Content.ReadFromJsonAsync<ProductInventoryDto>(ApiJsonOptions))!;
        Assert.Equal(10, stock.TotalOnHand);
        Assert.Equal(0, stock.TotalReserved);
        Assert.Equal(10, stock.TotalAvailable);

        // Audit history remains completely intact (StockIn + Reservation + ReservationRelease = 3).
        using var movResp = await admin.GetAsync($"{InventoryPath}/{productId}/movements");
        var movements = (await movResp.Content.ReadFromJsonAsync<InventoryPagedResult<StockMovementDto>>(ApiJsonOptions))!;
        Assert.Equal(3, movements.TotalCount);
    }

    private static HttpClient CreateCustomerClient(CatalogApiFactory factory, string userId)
    {
        var client = factory.CreateClient();
        var issuer = factory.Services.GetRequiredService<IAccessTokenIssuer>();
        var access = issuer.Issue(userId, $"{userId}@example.test", [AuthRoles.Customer]);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access.Token);
        return client;
    }

    private static async Task AssertProblemCode(HttpResponseMessage response, HttpStatusCode expectedStatus, string expectedCode)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
        var errors = doc.RootElement.GetProperty("errors");
        Assert.Contains(errors.EnumerateArray(), e => e.GetProperty("code").GetString() == expectedCode);
    }
}
