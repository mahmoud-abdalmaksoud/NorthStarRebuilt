using Xunit;

namespace NorthStar.Domain.Cart.Tests;

public sealed class CartTests
{
    [Fact]
    public void Add_creates_one_item_with_the_cart_and_product_identity()
    {
        var cart = Cart.Create("user-1");
        var productId = Guid.NewGuid();
        var variantId = Guid.NewGuid();

        var item = cart.AddProduct(productId, variantId, 2, 12.50m);

        Assert.Same(item, Assert.Single(cart.Items));
        Assert.Equal(cart.Id, item.CartId);
        Assert.Equal(productId, item.ProductId);
        Assert.Equal(variantId, item.VariantId);
        Assert.Equal(25m, item.Subtotal);
        Assert.True(cart.UpdatedAt > cart.CreatedAt);
    }

    [Fact]
    public void Adding_again_increases_quantity_and_refreshes_price()
    {
        var cart = Cart.Create("user-1");
        var productId = Guid.NewGuid();
        var original = cart.AddProduct(productId, null, 2, 12.50m);

        var added = cart.AddProduct(productId, null, 3, 10m);

        Assert.Same(original, added);
        Assert.Single(cart.Items);
        Assert.Equal(5, added.Quantity);
        Assert.Equal(50m, cart.Total);
    }

    [Fact]
    public void Update_remove_and_clear_keep_totals_consistent()
    {
        var cart = Cart.Create("user-1");
        var first = cart.AddProduct(Guid.NewGuid(), null, 2, 12.50m);
        var second = cart.AddProduct(Guid.NewGuid(), null, 3, 4m);

        cart.UpdateQuantity(first.Id, 4, 10m);
        Assert.Equal(40m, first.Subtotal);
        Assert.Equal(52m, cart.Total);

        cart.RemoveItem(second.Id);
        Assert.Equal(40m, cart.Total);
        Assert.Throws<InvalidOperationException>(() => cart.RemoveItem(second.Id));

        cart.Clear();
        Assert.Empty(cart.Items);
        Assert.Equal(0m, cart.Total);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Invalid_quantities_leave_the_cart_unchanged(int quantity)
    {
        var cart = Cart.Create("user-1");
        var item = cart.AddProduct(Guid.NewGuid(), null, 2, 10m);

        Assert.Throws<ArgumentOutOfRangeException>(() => cart.AddProduct(item.ProductId, null, quantity, 1m));
        Assert.Throws<ArgumentOutOfRangeException>(() => cart.UpdateQuantity(item.Id, quantity, 1m));
        Assert.Equal(20m, cart.Total);
    }

    [Fact]
    public void A_second_variant_or_overflow_leaves_the_original_line_unchanged()
    {
        var cart = Cart.Create("user-1");
        var item = cart.AddProduct(Guid.NewGuid(), Guid.NewGuid(), int.MaxValue, 1m);

        Assert.Throws<InvalidOperationException>(() => cart.AddProduct(item.ProductId, Guid.NewGuid(), 1, 1m));
        Assert.Throws<OverflowException>(() => cart.AddProduct(item.ProductId, item.VariantId, 1, 1m));
        Assert.Equal(int.MaxValue, Assert.Single(cart.Items).Quantity);
    }
}
