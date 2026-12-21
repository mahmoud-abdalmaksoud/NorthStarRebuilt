using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Domain.Products.ValueObjects;
using NorthStar.Infrastructure.Cart;
using NorthStar.Persistence.Cart;
using NorthStar.Persistence.Catalog;
using NorthStar.Persistence.Catalog.Tests;
using Xunit;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Integration.Cart.Tests;

public sealed class CartPersistenceFixture : IAsyncLifetime
{
    private SqlServerTestDatabase? _database;
    private ServiceProvider? _services;
    private bool _schemaReady;

    internal SqlServerTestDatabase Database =>
        _database ?? throw new InvalidOperationException("SQL Server test database is not initialized.");

    internal ServiceProvider Services =>
        _services ?? throw new InvalidOperationException("Cart service provider is not initialized.");

    public async Task InitializeAsync()
    {
        if (SqlServerTestDatabase.SkipReason is not null)
            return;

        _database = await SqlServerTestDatabase.CreateAsync(initializeSchema: false);
        _services = new ServiceCollection()
            .AddCartInfrastructure(_database.ConnectionString)
            .AddCatalogPersistence(_database.ConnectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await EnsureSchemaReadyAsync();
    }

    private async Task EnsureSchemaReadyAsync()
    {
        if (_schemaReady)
            return;

        await Database.ResetSchemaAsync();
        await using (var catalog = Database.CreateContext())
            await catalog.Database.EnsureCreatedAsync();

        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<CartDbContext>().Database.MigrateAsync();
        _schemaReady = true;
    }

    internal async Task<(SqlServerTestDatabase Database, ServiceProvider Services)> ResetToCatalogOnlyAsync()
    {
        await Database.ResetSchemaAsync();
        await using (var catalog = Database.CreateContext())
            await catalog.Database.EnsureCreatedAsync();
        _schemaReady = false;
        return (Database, Services);
    }

    internal async Task<(SqlServerTestDatabase Database, ServiceProvider Services)> ResetAsync()
    {
        await EnsureSchemaReadyAsync();
        await Database.ResetDataAsync();
        return (Database, Services);
    }

    public async Task DisposeAsync()
    {
        if (_services is not null)
            await _services.DisposeAsync();
        if (_database is not null)
            await _database.DisposeAsync();
    }
}

public sealed class CartPersistenceTests(CartPersistenceFixture shared) : IClassFixture<CartPersistenceFixture>
{
    [SqlServerFact]
    public async Task Migration_is_repeatable_and_reversible_in_the_shared_database()
    {
        var (database, services) = await shared.ResetToCatalogOnlyAsync();
        await using var scope = services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<CartDbContext>();

        await context.Database.MigrateAsync();
        await context.Database.MigrateAsync();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());

        await context.GetService<IMigrator>().MigrateAsync(Migration.InitialDatabase);
        Assert.Empty(await context.Database.GetAppliedMigrationsAsync());

        await using var catalog = database.CreateContext();
        Assert.Empty(await catalog.Products.ToListAsync());
        await context.Database.MigrateAsync();
        Assert.Empty(await context.Carts.ToListAsync());
    }

    [SqlServerFact]
    public async Task Cart_round_trips_with_orphan_deletion_and_case_sensitive_ownership()
    {
        var (_, services) = await shared.ResetAsync();
        await using var writeScope = services.CreateAsyncScope();
        var write = writeScope.ServiceProvider;

        var cart = ShoppingCart.Create("Owner");
        var item = cart.AddProduct(Guid.NewGuid(), Guid.NewGuid(), 2, 12.34m);
        var otherItem = cart.AddProduct(Guid.NewGuid(), null, 1, 5m);
        var repository = write.GetRequiredService<ICartRepository>();
        repository.Add(cart);
        Assert.True(await Save(write));

        await using var readScope = services.CreateAsyncScope();
        var read = readScope.ServiceProvider;
        repository = read.GetRequiredService<ICartRepository>();
        Assert.Null(await repository.GetAsync("owner", default));
        var loaded = await repository.GetForUpdateAsync("Owner", default);
        Assert.NotNull(loaded);
        Assert.Equal(cart.Id, loaded.Id);
        Assert.Equal(DateTimeKind.Utc, loaded.CreatedAt.Kind);
        Assert.Equal(DateTimeKind.Utc, loaded.UpdatedAt!.Value.Kind);
        Assert.Equal(29.68m, loaded.Total);
        var restoredItem = Assert.Single(loaded.Items, candidate => candidate.Id == item.Id);
        Assert.Equal(item.ProductId, restoredItem.ProductId);
        Assert.Equal(item.VariantId, restoredItem.VariantId);
        Assert.Equal(item.CartId, restoredItem.CartId);

        loaded.RemoveItem(otherItem.Id);
        Assert.True(await Save(read));
        Assert.Equal(item.Id, Assert.Single((await repository.GetAsync("Owner", default))!.Items).Id);
        loaded.Clear();
        Assert.True(await Save(read));
        Assert.Empty((await repository.GetAsync("Owner", default))!.Items);
    }

    [SqlServerFact]
    public async Task Constraints_and_rowversion_protect_the_cart_against_invalid_and_stale_writes()
    {
        var (_, services) = await shared.ResetAsync();
        await using var firstScope = services.CreateAsyncScope();
        await using var secondScope = services.CreateAsyncScope();
        var first = firstScope.ServiceProvider;
        var second = secondScope.ServiceProvider;
        var context = first.GetRequiredService<CartDbContext>();

        var cart = ShoppingCart.Create("owner");
        var item = cart.AddProduct(Guid.NewGuid(), null, 2, 3m);
        first.GetRequiredService<ICartRepository>().Add(cart);
        Assert.True(await Save(first));
        var secondRepository = second.GetRequiredService<ICartRepository>();
        secondRepository.Add(ShoppingCart.Create("owner"));
        Assert.False(await Save(second));

        var stale = (await secondRepository.GetForUpdateAsync("owner", default))!;
        cart.UpdateQuantity(item.Id, 3, 3m);
        Assert.True(await Save(first));
        stale.UpdateQuantity(item.Id, 9, 3m);
        Assert.False(await Save(second));

        await AssertRejectedInsert(context, cart.Id.Value, item.ProductId, quantity: 1, price: 1m, error: 2601);
        await AssertRejectedInsert(context, cart.Id.Value, Guid.NewGuid(), quantity: 0, price: 1m, error: 547);
        await AssertRejectedInsert(context, cart.Id.Value, Guid.NewGuid(), quantity: 1, price: -1m, error: 547);
        await AssertRejectedInsert(context, Guid.NewGuid(), Guid.NewGuid(), quantity: 1, price: 1m, error: 547);
        Assert.Equal(3, Assert.Single((await secondRepository.GetAsync("owner", default))!.Items).Quantity);
    }

    [SqlServerFact]
    public async Task Catalog_contract_reads_current_offers_images_and_soft_deletion_in_one_batch()
    {
        var (database, services) = await shared.ResetAsync();
        await using var catalog = database.CreateContext();
        var standalone = CatalogTestData.CreateProduct("STANDALONE");
        standalone.SetDiscountPrice(ProductPrice.From(57.25m));
        var variantProduct = CatalogTestData.CreateProduct("VARIANTS");
        variantProduct.SetDiscountPrice(ProductPrice.From(85m));
        var sizeA = CatalogTestData.CreateVariant(variantProduct, "SIZE-A", 77.50m);
        var sizeB = CatalogTestData.CreateVariant(variantProduct, "SIZE-B");
        variantProduct.AddVariant(sizeA);
        variantProduct.AddVariant(sizeB);
        variantProduct.SetVariantActive(sizeB.Id, false);
        variantProduct.AddImage(CatalogTestData.CreateImage(variantProduct, 0));
        var image = CatalogTestData.CreateImage(variantProduct, 1);
        variantProduct.AddImage(image, makePrimary: true);
        var inactive = CatalogTestData.CreateProduct("INACTIVE");
        inactive.Deactivate();
        var deleted = CatalogTestData.CreateProduct("DELETED");
        deleted.SoftDelete();
        catalog.Products.AddRange(standalone, variantProduct, inactive, deleted);
        await catalog.SaveChangesAsync();

        await using var scope = services.CreateAsyncScope();
        var reader = scope.ServiceProvider.GetRequiredService<ICartProductCatalog>();
        var products = await reader.GetProductsAsync(
            [standalone.Id.Value, variantProduct.Id.Value, inactive.Id.Value, deleted.Id.Value, Guid.NewGuid()], default);

        Assert.Equal(3, products.Count);
        Assert.False(products[inactive.Id.Value].IsActive);
        var direct = Assert.Single(products[standalone.Id.Value].Offers);
        Assert.Null(direct.VariantId);
        Assert.Null(direct.StockQuantity);
        Assert.Equal(57.25m, direct.UnitPrice);

        var variants = products[variantProduct.Id.Value];
        Assert.Equal(image.ImageUrl.Value, variants.ImageUrl);
        var available = Assert.Single(variants.Offers, offer => offer.VariantId == sizeA.Id.Value);
        Assert.Equal(77.50m, available.UnitPrice);
        Assert.Equal(10, available.StockQuantity);
        Assert.True(available.IsAvailable(10));
        Assert.False(available.IsAvailable(11));
        var unavailable = Assert.Single(variants.Offers, offer => offer.VariantId == sizeB.Id.Value);
        Assert.Equal(85m, unavailable.UnitPrice);
        Assert.False(unavailable.IsAvailable(1));
    }

    private static ServiceProvider CreateServices(SqlServerTestDatabase database)
    {
        var services = new ServiceCollection();
        services.AddCartInfrastructure(database.ConnectionString);
        services.AddCatalogPersistence(database.ConnectionString);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static Task<bool> Save(IServiceProvider services) =>
        services.GetRequiredService<ICartUnitOfWork>().TrySaveChangesAsync(default);

    private static async Task AssertRejectedInsert(CartDbContext context, Guid cartId, Guid productId,
        int quantity, decimal price, int error)
    {
        var exception = await Assert.ThrowsAsync<SqlException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT cart.CartItems (Id, CartId, ProductId, Quantity, UnitPrice)
            VALUES ({Guid.NewGuid()}, {cartId}, {productId}, {quantity}, {price});
            """));
        Assert.Equal(error, exception.Number);
    }
}
