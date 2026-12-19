using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Application.Cart.Commands;
using NorthStar.Application.Cart.Queries;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Infrastructure.Cart;
using NorthStar.Infrastructure.Catalog;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStarRebuilt;
using Xunit;

namespace NorthStar.Integration.Cart.Tests;

public sealed class CartSqlServerHttpTests(ReusableSqlDatabaseFixture dbFixture) : IClassFixture<ReusableSqlDatabaseFixture>
{
    private const string CartPath = "/api/cart";
    private const string ItemsPath = CartPath + "/items";
    private const string ProductsPath = "/api/catalog/admin/products";

    [SqlServerFact]
    public async Task Development_initialization_applies_the_cart_migration()
    {
        var database = await dbFixture.GetCleanEmptyDatabaseAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", database.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-cart"
        ]);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Catalog"] = database.ConnectionString })
            .Build();
        await using var services = new ServiceCollection()
            .AddLogging()
            .AddCatalogInfrastructure(config)
            .AddCartInfrastructure(database.ConnectionString)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var cart = scope.ServiceProvider.GetRequiredService<CartDbContext>();
        Assert.Equal(cart.Database.GetMigrations(), await cart.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await cart.Carts.ToListAsync());
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogDbContext>();
        Assert.Empty(await catalog.Database.GetAppliedMigrationsAsync());
    }

    [SqlServerFact]
    public async Task Cart_routes_use_live_catalog_data_and_scope_all_operations_to_the_signed_in_user()
    {
        var database = await dbFixture.GetCleanEmptyDatabaseAsync();
        await using var factory = new CatalogApiFactory(database.ConnectionString);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        }

        using var admin = factory.CreateAdminClient();
        using var owner = CartHttpContractTests.CreateCustomerClient(factory, "alice");
        using var other = CartHttpContractTests.CreateCustomerClient(factory, "bob");

        using var warehouseResp = await admin.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-CART",
            name = "Cart Test Warehouse",
            addressLine = "1 Test St",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, warehouseResp.StatusCode);
        var warehouseId = (await warehouseResp.Content.ReadFromJsonAsync<WarehouseDto>())!.Id;

        var empty = await ReadCart(owner);
        Assert.Null(empty.Id);
        Assert.Equal(0m, empty.Total);
        Assert.Empty(empty.Items);

        using var missing = await owner.PostAsJsonAsync(ItemsPath, new { productId = Guid.NewGuid(), quantity = 1 });
        await CartHttpContractTests.AssertProblem(missing, HttpStatusCode.NotFound, "cart.product_not_found", "productId");

        using var created = await admin.PostAsJsonAsync(ProductsPath,
            new { name = "Rain jacket", sku = "CART-JACKET", basePrice = 32m, discountPrice = 29.25m });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var productId = (await created.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        var productPath = ProductsPath + "/" + productId;
        var version = created.Headers.ETag!.ToString();

        using var variant = await ChangeProduct(admin, HttpMethod.Post, productPath + "/variants", version,
            new { size = "M", color = "Blue", variantSKU = "CART-JACKET-M", stockQuantity = 0, priceOverride = 25.50m });
        var variantId = (await variant.Content.ReadFromJsonAsync<ProductMutationResult>())!.ResourceId!.Value;
        version = variant.Headers.ETag!.ToString();
        using var stockJacket = await admin.PostAsJsonAsync("/api/inventory/receive", new
        {
            productId,
            productVariantId = variantId,
            warehouseId,
            quantity = 5,
            reason = "Seed jacket stock"
        });
        Assert.Equal(HttpStatusCode.OK, stockJacket.StatusCode);
        using var image = await ChangeProduct(admin, HttpMethod.Post, productPath + "/images", version,
            new { imageUrl = "https://example.test/jacket.jpg", makePrimary = true });
        version = image.Headers.ETag!.ToString();

        using var firstAdd = await owner.PostAsJsonAsync(ItemsPath, new { productId, quantity = 2, userId = "bob" });
        var receipt = await ReadReceipt(firstAdd);
        using var secondAdd = await owner.PostAsJsonAsync(ItemsPath, new { productId, quantity = 1, variantId });
        Assert.Equal(receipt, await ReadReceipt(secondAdd));
        var itemPath = $"{ItemsPath}/{receipt.ItemId}";
        var cart = await ReadCart(owner);
        Assert.Equal(receipt.CartId, cart.Id);
        var item = Assert.Single(cart.Items);
        Assert.Equal(variantId, item.VariantId);
        Assert.Equal("Rain jacket", item.ProductName);
        Assert.Equal("https://example.test/jacket.jpg", item.ProductImageUrl);
        Assert.Equal(3, item.Quantity);
        Assert.Equal(25.50m, item.UnitPrice);
        Assert.Equal(76.50m, item.Subtotal);
        Assert.Equal(item.Subtotal, cart.Total);
        Assert.True(item.IsAvailable);

        using var updateOther = await other.PutAsJsonAsync(itemPath, new { quantity = 4, userId = "alice" });
        await CartHttpContractTests.AssertProblem(updateOther, HttpStatusCode.NotFound, "cart.item_not_found");
        using var removeOther = await other.DeleteAsync(itemPath);
        await CartHttpContractTests.AssertProblem(removeOther, HttpStatusCode.NotFound, "cart.item_not_found");
        using var clearOther = await other.DeleteAsync(ItemsPath);
        Assert.Null((await ReadReceipt(clearOther)).CartId);
        Assert.Empty((await ReadCart(other)).Items);
        Assert.Single((await ReadCart(owner)).Items);

        using var reprice = await ChangeProduct(admin, HttpMethod.Put, $"{productPath}/variants/{variantId}", version,
            new { size = "M", color = "Blue", variantSKU = "CART-JACKET-M" });
        version = reprice.Headers.ETag!.ToString();
        Assert.Equal(87.75m, (await ReadCart(owner)).Total);

        using var update = await owner.PutAsJsonAsync(itemPath, new { quantity = 4, userId = "bob" });
        Assert.Equal(receipt, await ReadReceipt(update));
        Assert.Equal(117m, (await ReadCart(owner)).Total);

        using var reduceStock = await admin.PostAsJsonAsync("/api/inventory/decrease", new
        {
            productId,
            productVariantId = variantId,
            warehouseId,
            quantity = 3,
            reason = "Damaged stock write-off"
        });
        Assert.Equal(HttpStatusCode.OK, reduceStock.StatusCode);
        Assert.False(Assert.Single((await ReadCart(owner)).Items).IsAvailable);
        using var tooMany = await owner.PutAsJsonAsync(itemPath, new { quantity = 3 });
        await CartHttpContractTests.AssertProblem(tooMany, HttpStatusCode.Conflict, "cart.quantity_unavailable", "quantity");

        using var deactivate = await ChangeProduct(admin, HttpMethod.Put, productPath + "/status", version,
            new { isActive = false });
        version = deactivate.Headers.ETag!.ToString();
        using var unavailable = await owner.PutAsJsonAsync(itemPath, new { quantity = 1 });
        await CartHttpContractTests.AssertProblem(unavailable, HttpStatusCode.Conflict, "cart.product_unavailable");

        using var deleteProduct = await ChangeProduct(admin, HttpMethod.Delete, productPath, version);
        var retained = Assert.Single((await ReadCart(owner)).Items);
        Assert.False(retained.IsAvailable);
        Assert.Null(retained.ProductName);
        Assert.Equal(29.25m, retained.UnitPrice);
        using var remove = await owner.DeleteAsync(itemPath);
        Assert.Equal(receipt, await ReadReceipt(remove));
        Assert.Empty((await ReadCart(owner)).Items);

        using var direct = await admin.PostAsJsonAsync(ProductsPath,
            new { name = "Hat", sku = "CART-HAT", basePrice = 9.25m });
        Assert.Equal(HttpStatusCode.Created, direct.StatusCode);
        var directId = (await direct.Content.ReadFromJsonAsync<ProductMutationResult>())!.ProductId;
        using var stockDirect = await admin.PostAsJsonAsync("/api/inventory/receive", new
        {
            productId = directId,
            warehouseId,
            quantity = 5,
            reason = "Seed hat stock"
        });
        Assert.Equal(HttpStatusCode.OK, stockDirect.StatusCode);
        using var addDirect = await owner.PostAsJsonAsync(ItemsPath, new { productId = directId, quantity = 1 });
        Assert.Equal(receipt.CartId, (await ReadReceipt(addDirect)).CartId);
        Assert.Null(Assert.Single((await ReadCart(owner)).Items).VariantId);
        using var clear = await owner.DeleteAsync(ItemsPath);
        Assert.Equal(receipt.CartId, (await ReadReceipt(clear)).CartId);
        Assert.Empty((await ReadCart(owner)).Items);
    }

    private static async Task<HttpResponseMessage> ChangeProduct(HttpClient client, HttpMethod method, string path,
        string version, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("If-Match", version);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    private static async Task<CartMutationResult> ReadReceipt(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CartMutationResult>())!;
    }

    private static async Task<CartDto> ReadCart(HttpClient client)
    {
        using var response = await client.GetAsync(CartPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<CartDto>())!;
    }
}
