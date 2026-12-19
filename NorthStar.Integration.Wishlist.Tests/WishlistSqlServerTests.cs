using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Api.Catalog.Tests;
using NorthStar.Application.Catalog.Common;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Wishlist.Abstractions;
using NorthStar.Application.Wishlist.Commands;
using NorthStar.Application.Wishlist.Queries;
using NorthStar.Domain.Wishlist;
using NorthStar.Infrastructure.Wishlist;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using NorthStar.Persistence.Inventory;
using NorthStar.Persistence.Wishlist;
using NorthStarRebuilt;
using Xunit;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Integration.Wishlist.Tests;

public sealed class WishlistSqlServerFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private CatalogApiFactory? _factory;
    private bool _schemaMigrated;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal CatalogApiFactory Factory =>
        _factory ?? throw new InvalidOperationException("Wishlist API factory is not initialized.");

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

        await Database.ResetSchemaAsync();
        await using var scope = Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CatalogDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<WishlistDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<InventoryDbContext>().Database.MigrateAsync();
        _schemaMigrated = true;
    }

    internal async Task<SqlServerTestDatabase> ResetToCatalogOnlyAsync()
    {
        await Database.ResetSchemaAsync();
        await using (var catalog = Database.CreateContext())
            await catalog.Database.EnsureCreatedAsync();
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

public sealed class WishlistSqlServerTests(WishlistSqlServerFixture shared) : IClassFixture<WishlistSqlServerFixture>
{
    private const string WishlistPath = "/api/wishlist";
    private const string ItemsPath = WishlistPath + "/items";
    private const string ProductsPath = "/api/catalog/admin/products";

    [SqlServerFact]
    public async Task Signed_in_customers_manage_their_own_wishlist_with_paged_live_catalog_details()
    {
        var factory = await shared.ResetAndGetFactoryAsync();

        using var admin = factory.CreateAdminClient();
        using var owner = WishlistHttpContractTests.CreateCustomerClient(factory, "alice");
        using var other = WishlistHttpContractTests.CreateCustomerClient(factory, "ALICE");

        using var warehouseResp = await admin.PostAsJsonAsync("/api/warehouses", new
        {
            code = "WH-WISH",
            name = "Wishlist Test Warehouse",
            addressLine = "1 Test St",
            city = "Cairo",
            country = "Egypt"
        });
        Assert.Equal(HttpStatusCode.Created, warehouseResp.StatusCode);
        var warehouseId = (await warehouseResp.Content.ReadFromJsonAsync<WarehouseDto>())!.Id;

        var empty = await ReadPage(owner);
        Assert.Null(empty.Id);
        Assert.Empty(empty.Items);
        Assert.Equal(0, empty.TotalCount);
        using var missingProduct = await owner.PostAsJsonAsync(ItemsPath, new { productId = Guid.NewGuid() });
        await WishlistHttpContractTests.AssertProblem(missingProduct, HttpStatusCode.NotFound, "wishlist.product_not_found");

        var (first, firstVersion) = await CreateProduct(admin, "WISHLIST-JACKET", "Rain jacket");
        var (second, secondVersion) = await CreateProduct(admin, "WISHLIST-HAT", "Winter hat");
        using var stockFirst = await admin.PostAsJsonAsync("/api/inventory/receive", new
        {
            productId = first,
            warehouseId,
            quantity = 4,
            reason = "Seed wishlist jacket stock"
        });
        Assert.Equal(HttpStatusCode.OK, stockFirst.StatusCode);
        firstVersion = await ChangeProduct(admin, HttpMethod.Post, $"{ProductsPath}/{first}/images", firstVersion,
            new { imageUrl = "https://example.test/rain-jacket.jpg", makePrimary = true });
        await ChangeProduct(admin, HttpMethod.Put, $"{ProductsPath}/{second}/status", secondVersion,
            new { isActive = false });

        var concurrent = await Task.WhenAll(
            owner.PostAsJsonAsync(ItemsPath, new { productId = first, customerId = "ALICE" }),
            owner.PostAsJsonAsync(ItemsPath, new { productId = first }));
        using var added = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.OK);
        using var duplicate = Assert.Single(concurrent, response => response.StatusCode == HttpStatusCode.Conflict);
        await WishlistHttpContractTests.AssertProblem(duplicate, HttpStatusCode.Conflict, "wishlist.already_saved");
        var receipt = await ReadReceipt(added);
        Assert.NotNull(receipt.WishlistId);
        Assert.Equal(first, receipt.ProductId);
        Assert.True(await Exists(owner, first));
        Assert.False(await Exists(other, first));

        using var savedSecond = await owner.PostAsJsonAsync(ItemsPath, new { productId = second });
        Assert.Equal(receipt.WishlistId, (await ReadReceipt(savedSecond)).WishlistId);
        var newest = await ReadPage(owner, "?pageSize=1");
        Assert.Equal(2, newest.TotalCount);
        Assert.Equal(1, newest.PageSize);
        var inactive = Assert.Single(newest.Items);
        Assert.Equal(second, inactive.ProductId);
        Assert.Equal("Winter hat", inactive.ProductName);
        Assert.False(inactive.IsAvailable);

        var oldest = await ReadPage(owner, "?pageSize=1&descending=false&customerId=ALICE");
        var item = Assert.Single(oldest.Items);
        Assert.Equal(first, item.ProductId);
        Assert.True(inactive.AddedAt > item.AddedAt);
        Assert.Equal(DateTimeKind.Utc, item.AddedAt.Kind);
        Assert.Equal("Rain jacket", item.ProductName);
        Assert.Equal("https://example.test/rain-jacket.jpg", item.ProductImageUrl);
        Assert.True(item.IsAvailable);
        var nextPage = await ReadPage(owner, "?page=2&pageSize=1");
        Assert.Equal(first, Assert.Single(nextPage.Items).ProductId);
        Assert.Equal(2, nextPage.Page);

        using var removeOther = await other.DeleteAsync($"{ItemsPath}/{first}?customerId=alice");
        await WishlistHttpContractTests.AssertProblem(removeOther, HttpStatusCode.NotFound, "wishlist.item_not_found");
        using var clearMissing = await other.DeleteAsync(ItemsPath);
        Assert.Null((await ReadReceipt(clearMissing)).WishlistId);
        using var addOther = await other.PostAsJsonAsync(ItemsPath, new { productId = first });
        Assert.NotEqual(receipt.WishlistId, (await ReadReceipt(addOther)).WishlistId);
        using var clearOther = await other.DeleteAsync($"{ItemsPath}?customerId=alice");
        await ReadReceipt(clearOther);
        Assert.Empty((await ReadPage(other)).Items);
        Assert.Equal(2, (await ReadPage(owner)).TotalCount);

        await ChangeProduct(admin, HttpMethod.Delete, $"{ProductsPath}/{first}", firstVersion);
        var deleted = Assert.Single((await ReadPage(owner)).Items, entry => entry.ProductId == first);
        Assert.Null(deleted.ProductName);
        Assert.Null(deleted.ProductImageUrl);
        Assert.False(deleted.IsAvailable);
        Assert.True(await Exists(owner, first));
        using var removed = await owner.DeleteAsync($"{ItemsPath}/{first}");
        Assert.Equal(receipt, await ReadReceipt(removed));
        Assert.False(await Exists(owner, first));

        using var cleared = await owner.DeleteAsync(ItemsPath);
        Assert.Equal(new WishlistMutationResult(receipt.WishlistId, null), await ReadReceipt(cleared));
        var result = await ReadPage(owner);
        Assert.Equal(receipt.WishlistId, result.Id);
        Assert.Equal(0, result.TotalCount);
        Assert.Empty(result.Items);
    }

    [SqlServerFact]
    public async Task Migration_has_independent_history_and_can_be_rolled_back_and_reapplied()
    {
        var database = await shared.ResetToCatalogOnlyAsync();
        await Program.Main(
        [
            "--environment", "Development",
            "--ConnectionStrings:Catalog", database.ConnectionString,
            "--DatabaseLogging:Enabled", "false",
            "--Caching:Redis:Enabled", "false",
            "--Elasticsearch:Enabled", "false",
            "--SemanticSearch:Enabled", "false",
            "--SemanticSearch:EnableBackgroundEmbeddingWorker", "false",
            "--initialize-wishlist"
        ]);

        await using var services = new ServiceCollection()
            .AddLogging()
            .AddWishlistInfrastructure(database.ConnectionString)
            .BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<WishlistDbContext>();
        await context.Database.MigrateAsync();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        await context.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await context.Database.GetAppliedMigrationsAsync());

        await using var catalog = database.CreateContext();
        Assert.Empty(await catalog.Products.ToListAsync());
        await context.Database.MigrateAsync();
        Assert.Empty(await context.Wishlists.ToListAsync());
    }

    [SqlServerFact]
    public async Task Constraints_and_rowversion_enforce_ownership_uniqueness_and_atomic_changes()
    {
        var factory = await shared.ResetAndGetFactoryAsync();
        await using var firstScope = factory.Services.CreateAsyncScope();
        await using var secondScope = factory.Services.CreateAsyncScope();
        var first = firstScope.ServiceProvider;
        var second = secondScope.ServiceProvider;
        var context = first.GetRequiredService<WishlistDbContext>();

        var wishlist = SavedWishlist.Create("customer");
        var productId = Guid.NewGuid();
        wishlist.AddProduct(productId, 3);
        first.GetRequiredService<IWishlistRepository>().Add(wishlist);
        Assert.True(await Save(first));
        var secondRepository = second.GetRequiredService<IWishlistRepository>();
        secondRepository.Add(SavedWishlist.Create("customer"));
        Assert.False(await Save(second));

        var stale = (await secondRepository.GetForUpdateAsync("customer", default))!;
        Assert.Equal(DateTimeKind.Utc, stale.CreatedAt.Kind);
        Assert.Equal(DateTimeKind.Utc, stale.UpdatedAt!.Value.Kind);
        var confirmedId = Guid.NewGuid();
        wishlist.AddProduct(confirmedId, 3);
        Assert.True(await Save(first));
        var uncommittedId = Guid.NewGuid();
        stale.AddProduct(uncommittedId, 3);
        Assert.False(await Save(second));
        Assert.False(await secondRepository.ContainsAsync("customer", uncommittedId, default));
        Assert.True(await secondRepository.ContainsAsync("customer", confirmedId, default));

        await AssertRejectedInsert(context, wishlist.Id.Value, productId, 2601);
        await AssertRejectedInsert(context, wishlist.Id.Value, Guid.Empty, 547);
        await AssertRejectedInsert(context, Guid.NewGuid(), Guid.NewGuid(), 547);
        Assert.Equal(1, await context.Wishlists.Where(entry => entry.Id == wishlist.Id).ExecuteDeleteAsync());
        Assert.False(await secondRepository.ContainsAsync("customer", productId, default));
        Assert.Equal(0, await context.Set<WishlistItem>().CountAsync());
    }

    private static Task<bool> Save(IServiceProvider services) =>
        services.GetRequiredService<IWishlistUnitOfWork>().TrySaveChangesAsync(default);

    private static async Task AssertRejectedInsert(WishlistDbContext context, Guid wishlistId, Guid productId, int number)
    {
        var failure = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT wishlist.WishlistItems (Id, WishlistId, ProductId, AddedAt)
            VALUES ({Guid.NewGuid()}, {wishlistId}, {productId}, SYSUTCDATETIME());
            """));
        Assert.Equal(number, failure.Number);
    }

    private static async Task<(Guid Id, string Version)> CreateProduct(HttpClient admin, string sku, string name)
    {
        using var result = await admin.PostAsJsonAsync(ProductsPath, new { name, sku, basePrice = 10m });
        Assert.Equal(HttpStatusCode.Created, result.StatusCode);
        var data = await result.Content.ReadFromJsonAsync<ProductMutationResult>();
        return (data!.ProductId, result.Headers.ETag!.ToString());
    }

    private static async Task<string> ChangeProduct(HttpClient admin, HttpMethod method, string path, string version,
        object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("If-Match", version);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        using var response = await admin.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response.Headers.ETag!.ToString();
    }

    private static async Task<WishlistDto> ReadPage(HttpClient client, string query = "")
    {
        using var response = await client.GetAsync(WishlistPath + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return (await response.Content.ReadFromJsonAsync<WishlistDto>())!;
    }

    private static async Task<bool> Exists(HttpClient client, Guid productId) =>
        (await client.GetFromJsonAsync<WishlistItemExistsDto>($"{ItemsPath}/{productId}/exists"))!.Exists;

    private static async Task<WishlistMutationResult> ReadReceipt(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<WishlistMutationResult>())!;
    }
}
