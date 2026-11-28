using MediatR;
using Microsoft.Extensions.DependencyInjection;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using NorthStar.Application.Inventory.Queries;
using NorthStar.Application.Wishlist.Abstractions;
using NorthStar.Application.Wishlist.Commands;
using NorthStar.Application.Wishlist.Queries;
using Xunit;
using SavedWishlist = NorthStar.Domain.Wishlist.Wishlist;

namespace NorthStar.Application.Wishlist.Tests;

public sealed class WishlistRequestsTests : IDisposable
{
    private const string Customer = "customer";
    private readonly FakeStore _store = new();
    private readonly FakeCatalog _catalog = new();
    private readonly FakeInventory _inventory = new();
    private readonly ServiceProvider _services;
    private readonly IServiceScope _scope;
    private ISender Sender => _scope.ServiceProvider.GetRequiredService<ISender>();

    public WishlistRequestsTests()
    {
        var services = new ServiceCollection();
        services.AddWishlistApplication(maxItems: 2);
        services.AddSingleton<IWishlistRepository>(_store);
        services.AddSingleton<IWishlistUnitOfWork>(_store);
        services.AddSingleton<ICartProductCatalog>(_catalog);
        services.AddSingleton<IInventoryAvailabilityService>(_inventory);
        _services = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        _scope = _services.CreateScope();
    }

    [Fact]
    public async Task Add_uses_catalog_and_reports_saved_products_and_capacity()
    {
        var first = _catalog.AddProduct(isActive: false);
        var second = _catalog.AddProduct();
        var third = _catalog.AddProduct();

        var saved = Success(await Sender.Send(new AddWishlistItem(Customer, first)));
        Assert.Equal(new WishlistMutationResult(saved.WishlistId, first), saved);
        Assert.Equal([first], Assert.Single(_catalog.Reads));
        Assert.True(Success(await Sender.Send(new CheckWishlistItem(Customer, first))).Exists);

        AssertFailure(await Sender.Send(new AddWishlistItem(Customer, first)), "wishlist.already_saved");
        Assert.Single(_catalog.Reads);
        Success(await Sender.Send(new AddWishlistItem(Customer, second)));
        AssertFailure(await Sender.Send(new AddWishlistItem(Customer, third)), "wishlist.capacity_reached");
        Assert.Equal(2, _store.SaveCalls);
    }

    [Fact]
    public async Task Missing_products_and_catalog_failures_do_not_write()
    {
        var productId = Guid.NewGuid();
        AssertFailure(await Sender.Send(new AddWishlistItem(Customer, productId)), "wishlist.product_not_found");

        _catalog.Failure = new InvalidOperationException("Catalog unavailable");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Sender.Send(new AddWishlistItem(Customer, productId)));

        Assert.Empty(_store.Wishlists);
        Assert.Equal(0, _store.SaveCalls);
    }

    [Fact]
    public async Task Paging_enriches_only_the_requested_page_and_keeps_deleted_products()
    {
        var first = _catalog.AddProduct();
        var second = _catalog.AddProduct();
        _inventory.SetStock(first, null, 5);
        _inventory.SetStock(second, null, 5);
        Success(await Sender.Send(new AddWishlistItem(Customer, first)));
        Success(await Sender.Send(new AddWishlistItem(Customer, second)));
        _catalog.Products.Remove(second);
        _catalog.Reads.Clear();

        var newest = Success(await Sender.Send(new GetWishlist(Customer, PageSize: 1)));
        var unavailable = Assert.Single(newest.Items);
        Assert.Equal(second, unavailable.ProductId);
        Assert.Null(unavailable.ProductName);
        Assert.False(unavailable.IsAvailable);
        Assert.Equal(2, newest.TotalCount);
        Assert.Equal([second], Assert.Single(_catalog.Reads));

        var oldest = Success(await Sender.Send(new GetWishlist(Customer, PageSize: 1, Descending: false)));
        var item = Assert.Single(oldest.Items);
        Assert.Equal(first, item.ProductId);
        Assert.Equal("Jacket", item.ProductName);
        Assert.Equal("https://example.test/jacket.jpg", item.ProductImageUrl);
        Assert.True(item.IsAvailable);
    }

    [Fact]
    public async Task Wishlist_operations_are_scoped_to_the_customer()
    {
        var productId = _catalog.AddProduct();
        Success(await Sender.Send(new AddWishlistItem(Customer, productId)));

        AssertFailure(await Sender.Send(new RemoveWishlistItem("other", productId)), "wishlist.item_not_found");
        Assert.False(Success(await Sender.Send(new CheckWishlistItem("other", productId))).Exists);
        Assert.Null(Success(await Sender.Send(new ClearWishlist("other"))).WishlistId);
        Assert.Empty(Success(await Sender.Send(new GetWishlist("other"))).Items);
        Assert.True(Success(await Sender.Send(new CheckWishlistItem(Customer, productId))).Exists);

        Success(await Sender.Send(new RemoveWishlistItem(Customer, productId)));
        Assert.False(Success(await Sender.Send(new CheckWishlistItem(Customer, productId))).Exists);
        AssertFailure(await Sender.Send(new RemoveWishlistItem(Customer, productId)), "wishlist.item_not_found");

        Success(await Sender.Send(new AddWishlistItem(Customer, productId)));
        Assert.NotNull(Success(await Sender.Send(new ClearWishlist(Customer))).WishlistId);
        Assert.Empty(Success(await Sender.Send(new GetWishlist(Customer))).Items);
    }

    [Fact]
    public async Task Invalid_requests_fail_before_catalog_or_storage_access()
    {
        AssertFailure(await Sender.Send(new AddWishlistItem(Customer, Guid.Empty)), "wishlist.validation");
        AssertFailure(await Sender.Send(new RemoveWishlistItem(Customer, Guid.Empty)), "wishlist.validation");
        AssertFailure(await Sender.Send(new CheckWishlistItem(Customer, Guid.Empty)), "wishlist.validation");
        AssertFailure(await Sender.Send(new GetWishlist(Customer, Page: -1)), "wishlist.validation");
        AssertFailure(await Sender.Send(new GetWishlist(Customer, PageSize: 101)), "wishlist.validation");
        AssertFailure(await Sender.Send(new ClearWishlist("")), "wishlist.validation");
        Assert.Equal(0, _store.ReadCalls);
        Assert.Empty(_catalog.Reads);
    }

    [Theory]
    [InlineData(true, "wishlist.already_saved")]
    [InlineData(false, "wishlist.concurrency")]
    public async Task Conflicts_check_if_the_requested_product_was_saved_concurrently(bool concurrentlySaved, string code)
    {
        var product = _catalog.AddProduct();
        _store.SaveSucceeds = false;
        _store.ConcurrentProduct = concurrentlySaved ? product : null;

        AssertFailure(await Sender.Send(new AddWishlistItem(Customer, product)), code);
        Assert.Empty(_store.Wishlists);
    }

    private static T Success<T>(Result<T> result)
    {
        Assert.True(result.IsSuccess, string.Join(", ", result.Errors.Select(error => error.Message)));
        return result.Value;
    }

    private static void AssertFailure<T>(Result<T> result, string code) =>
        Assert.Equal(code, Assert.Single(result.Errors).Code);

    public void Dispose()
    {
        _scope.Dispose();
        _services.Dispose();
    }

    private sealed class FakeCatalog : ICartProductCatalog
    {
        internal Dictionary<Guid, CartProduct> Products { get; } = [];
        internal List<Guid[]> Reads { get; } = [];
        internal Exception? Failure { get; set; }

        internal Guid AddProduct(bool isActive = true)
        {
            var id = Guid.NewGuid();
            Products.Add(id, new(id, "Jacket", "https://example.test/jacket.jpg", isActive, [new(null, 10m, true, null)]));
            return id;
        }

        public Task<IReadOnlyDictionary<Guid, CartProduct>> GetProductsAsync(
            IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Reads.Add(productIds.ToArray());
            if (Failure is not null) throw Failure;
            IReadOnlyDictionary<Guid, CartProduct> result = Products.Where(pair => productIds.Contains(pair.Key)).ToDictionary();
            return Task.FromResult(result);
        }
    }

    private sealed class FakeStore : IWishlistRepository, IWishlistUnitOfWork
    {
        internal Dictionary<string, SavedWishlist> Wishlists { get; } = new(StringComparer.Ordinal);
        internal int ReadCalls { get; private set; }
        internal int SaveCalls { get; private set; }
        internal bool SaveSucceeds { get; set; } = true;
        internal Guid? ConcurrentProduct { get; set; }
        private SavedWishlist? _newWishlist;

        public Task<SavedWishlist?> GetForUpdateAsync(string customerId, CancellationToken cancellationToken)
        {
            ReadCalls++;
            return Task.FromResult(Wishlists.GetValueOrDefault(customerId));
        }

        public async Task<WishlistPage> GetPageAsync(string customerId, int page, int pageSize, bool descending,
            CancellationToken cancellationToken)
        {
            var wishlist = await GetForUpdateAsync(customerId, cancellationToken);
            if (wishlist is null) return new(null, [], 0);
            var items = descending ? wishlist.Items.OrderByDescending(item => item.AddedAt)
                : wishlist.Items.OrderBy(item => item.AddedAt);
            return new(wishlist.Id.Value, items.Skip((page - 1) * pageSize).Take(pageSize)
                .Select(item => new SavedWishlistItem(item.ProductId, item.AddedAt)).ToArray(), wishlist.Items.Count);
        }

        public async Task<bool> ContainsAsync(string customerId, Guid productId, CancellationToken cancellationToken) =>
            (await GetForUpdateAsync(customerId, cancellationToken))?.ContainsProduct(productId) == true ||
            (customerId == Customer && productId == ConcurrentProduct);

        public void Add(SavedWishlist wishlist) => _newWishlist = wishlist;

        public Task<bool> TrySaveChangesAsync(CancellationToken cancellationToken)
        {
            SaveCalls++;
            if (SaveSucceeds && _newWishlist is not null)
                Wishlists.Add(_newWishlist.CustomerId, _newWishlist);

            _newWishlist = null;
            return Task.FromResult(SaveSucceeds);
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
