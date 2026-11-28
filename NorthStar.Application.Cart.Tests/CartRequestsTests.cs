using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Cart.Commands;
using NorthStar.Application.Cart.Queries;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using Xunit;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Application.Cart.Tests;

public sealed class CartRequestsTests : IDisposable
{
    private const string Owner = "owner";
    private readonly FakeStore _store = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakeInventory _inventory = new();
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private ISender Sender => _scope.ServiceProvider.GetRequiredService<ISender>();

    public CartRequestsTests()
    {
        var services = new ServiceCollection();
        services.AddCartApplication();
        services.AddSingleton<ICartRepository>(_store);
        services.AddSingleton<ICartUnitOfWork>(_store);
        services.AddSingleton<ICartProductCatalog>(_catalog);
        services.AddSingleton<IInventoryAvailabilityService>(_inventory);
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        _scope = _provider.CreateScope();
    }

    [Fact]
    public async Task Add_increments_the_same_item_using_current_price_and_stock()
    {
        var productId = AddProduct(5);
        var first = AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 2)));
        var second = AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 3)));
        Assert.Equal(first, second);

        AssertFailure(await Sender.Send(new AddCartItem(Owner, productId, 1)), "cart.quantity_unavailable");
        var product = _catalog.Products[productId];
        _catalog.Products[productId] = product with { Offers = [product.Offers[0] with { UnitPrice = 8m }] };

        var cart = AssertSuccess(await Sender.Send(new GetCart(Owner)));
        var item = Assert.Single(cart.Items);
        Assert.Equal("Tee", item.ProductName);
        Assert.Equal(5, item.Quantity);
        Assert.Equal(8m, item.UnitPrice);
        Assert.Equal(40m, item.Subtotal);
        Assert.Equal(40m, cart.Total);
        Assert.True(item.IsAvailable);
        Assert.Equal(2, _store.SaveCalls);
    }

    [Fact]
    public async Task Missing_and_unavailable_products_do_not_create_a_cart()
    {
        AssertFailure(await Sender.Send(new AddCartItem(Owner, Guid.NewGuid(), 1)), "cart.product_not_found");
        AssertFailure(await Sender.Send(new AddCartItem(Owner, AddProduct(10, isActive: false), 1)), "cart.product_unavailable");
        AssertFailure(await Sender.Send(new AddCartItem(Owner, AddProduct(0), 1)), "cart.product_unavailable");
        Assert.Empty(_store.Carts);
        Assert.Equal(0, _store.SaveCalls);
    }

    [Fact]
    public async Task Update_checks_the_existing_variant_and_revalidates_availability()
    {
        var productId = AddProduct(6);
        var itemId = AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 2))).ItemId!.Value;
        AssertSuccess(await Sender.Send(new UpdateCartItem(Owner, itemId, 4)));
        AssertFailure(await Sender.Send(new UpdateCartItem(Owner, itemId, 7)), "cart.quantity_unavailable");

        var product = _catalog.Products[productId];
        _catalog.Products[productId] = product with { IsActive = false };
        AssertFailure(await Sender.Send(new UpdateCartItem(Owner, itemId, 1)), "cart.product_unavailable");

        _catalog.Products.Remove(productId);
        var item = Assert.Single(AssertSuccess(await Sender.Send(new GetCart(Owner))).Items);
        Assert.Equal(4, item.Quantity);
        Assert.Equal(10m, item.UnitPrice);
        Assert.False(item.IsAvailable);
        Assert.Equal(2, _store.SaveCalls);
    }

    [Fact]
    public async Task Product_with_multiple_purchasable_variants_requires_a_selection()
    {
        var productId = AddProduct(6);
        var product = _catalog.Products[productId];
        var secondVariant = Guid.NewGuid();
        _catalog.Products[productId] = product with
        {
            Offers = [product.Offers[0], new(secondVariant, 12m, true, 6)]
        };
        _inventory.SetStock(productId, secondVariant, 6);

        AssertFailure(await Sender.Send(new AddCartItem(Owner, productId, 1)), "cart.variant_required");
        AssertFailure(await Sender.Send(new AddCartItem(Owner, productId, 1, Guid.NewGuid())), "cart.variant_not_found");
        var added = AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 1, secondVariant)));
        AssertFailure(await Sender.Send(new AddCartItem(Owner, productId, 1, product.Offers[0].VariantId)),
            "cart.variant_conflict");
        Assert.Equal(added, AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 1))));
        var item = Assert.Single(AssertSuccess(await Sender.Send(new GetCart(Owner))).Items);
        Assert.Equal(secondVariant, item.VariantId);
        Assert.Equal(24m, item.Subtotal);
    }

    [Fact]
    public async Task Cart_operations_only_use_the_requested_owner()
    {
        var productId = AddProduct(10);
        var ownerItem = AssertSuccess(await Sender.Send(new AddCartItem(Owner, productId, 1))).ItemId!.Value;
        var otherCart = AssertSuccess(await Sender.Send(new AddCartItem("other", productId, 2)));

        AssertFailure(await Sender.Send(new UpdateCartItem("other", ownerItem, 2)), "cart.item_not_found");
        AssertFailure(await Sender.Send(new RemoveCartItem("other", ownerItem)), "cart.item_not_found");
        Assert.Equal(otherCart.ItemId, Assert.Single(AssertSuccess(await Sender.Send(new GetCart("other"))).Items).Id);
        AssertSuccess(await Sender.Send(new ClearCart("other")));
        Assert.Empty(AssertSuccess(await Sender.Send(new GetCart("other"))).Items);
        Assert.Single(AssertSuccess(await Sender.Send(new GetCart(Owner))).Items);

        AssertSuccess(await Sender.Send(new RemoveCartItem(Owner, ownerItem)));
        AssertFailure(await Sender.Send(new RemoveCartItem(Owner, ownerItem)), "cart.item_not_found");
        Assert.Empty(AssertSuccess(await Sender.Send(new GetCart(Owner))).Items);
    }

    [Fact]
    public async Task Missing_cart_is_empty_without_reading_catalog_or_writing()
    {
        var cart = AssertSuccess(await Sender.Send(new GetCart(Owner)));
        Assert.Null(cart.Id);
        Assert.Empty(cart.Items);
        Assert.Equal(0m, cart.Total);
        Assert.Null(AssertSuccess(await Sender.Send(new ClearCart(Owner))).CartId);
        Assert.Equal(0, _catalog.Reads);
        Assert.Equal(0, _store.SaveCalls);
    }

    [Fact]
    public async Task Validators_reject_invalid_identifiers_and_quantities_before_catalog_access()
    {
        AssertFailure(await Sender.Send(new AddCartItem(Owner, Guid.Empty, 1)), "cart.validation");
        AssertFailure(await Sender.Send(new AddCartItem(Owner, Guid.NewGuid(), 0)), "cart.validation");
        AssertFailure(await Sender.Send(new AddCartItem(Owner, Guid.NewGuid(), 1, Guid.Empty)), "cart.validation");
        AssertFailure(await Sender.Send(new UpdateCartItem(Owner, Guid.NewGuid(), -1)), "cart.validation");
        AssertFailure(await Sender.Send(new RemoveCartItem(Owner, Guid.Empty)), "cart.validation");
        Assert.Equal(0, _catalog.Reads);
        Assert.Equal(0, _store.SaveCalls);
    }

    [Fact]
    public async Task Concurrent_writes_return_a_conflict()
    {
        _store.SaveSucceeds = false;
        AssertFailure(await Sender.Send(new AddCartItem(Owner, AddProduct(10), 1)), "cart.concurrency");
    }

    private Guid AddProduct(int stockQuantity, bool isActive = true)
    {
        var id = Guid.NewGuid();
        var variantId = Guid.NewGuid();
        _catalog.Products.Add(id, new(id, "Tee", "https://example.test/tee.png", isActive,
            [new(variantId, 10m, true, stockQuantity)]));
        _inventory.SetStock(id, variantId, stockQuantity);
        return id;
    }

    private static T AssertSuccess<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, string.Join(", ", result.Errors.Select(error => error.Message)));
        return result.Value;
    }

    private static void AssertFailure<T>(Result<T> result, string code)
    {
        Assert.False(result.IsSuccess);
        Assert.Equal(code, Assert.Single(result.Errors).Code);
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    private sealed class FakeStore : ICartRepository, ICartUnitOfWork
    {
        internal Dictionary<string, ShoppingCart> Carts { get; } = new(StringComparer.Ordinal);
        internal int SaveCalls { get; private set; }
        internal bool SaveSucceeds { get; set; } = true;

        public Task<ShoppingCart?> GetAsync(string userId, CancellationToken cancellationToken) =>
            Task.FromResult(Carts.GetValueOrDefault(userId));

        public Task<ShoppingCart?> GetForUpdateAsync(string userId, CancellationToken cancellationToken) =>
            GetAsync(userId, cancellationToken);

        public void Add(ShoppingCart cart) => Carts.Add(cart.UserId, cart);

        public Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            return Task.FromResult(SaveSucceeds);
        }
    }

    private sealed class FakeCatalog : ICartProductCatalog
    {
        internal Dictionary<Guid, CartProduct> Products { get; } = [];
        internal int Reads { get; private set; }

        public Task<IReadOnlyDictionary<Guid, CartProduct>> GetProductsAsync(
            IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
        {
            Reads++;
            IReadOnlyDictionary<Guid, CartProduct> result = Products.Where(pair => productIds.Contains(pair.Key))
                .ToDictionary();
            return Task.FromResult(result);
        }
    }

    private sealed class FakeInventory : IInventoryAvailabilityService
    {
        private readonly Dictionary<ProductStockKey, ProductStockAvailability> _stock = [];

        internal void SetStock(Guid productId, Guid? variantId, int available) =>
            _stock[new ProductStockKey(productId, variantId)] =
                new ProductStockAvailability(productId, variantId, available, 0, available, available > 0);

        public Task<IReadOnlyDictionary<ProductStockKey, ProductStockAvailability>> GetAvailabilityAsync(
            IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
        {
            IReadOnlyDictionary<ProductStockKey, ProductStockAvailability> result = _stock
                .Where(pair => productIds.Contains(pair.Key.ProductId))
                .ToDictionary();
            return Task.FromResult(result);
        }

        public Task<ProductAvailabilityDto> GetProductAvailabilityAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProductAvailabilityDto(productId, 0, false, []));
    }
}
