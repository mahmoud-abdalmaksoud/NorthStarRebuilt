using Xunit;

namespace NorthStar.Domain.Wishlist.Tests;

public sealed class WishlistTests
{
    [Fact]
    public void New_wishlist_has_one_owner_and_an_empty_collection()
    {
        var wishlist = Wishlist.Create("customer");

        Assert.NotEqual(Guid.Empty, wishlist.Id.Value);
        Assert.Equal("customer", wishlist.CustomerId);
        Assert.Equal(DateTimeKind.Utc, wishlist.CreatedAt.Kind);
        Assert.Null(wishlist.UpdatedAt);
        Assert.Empty(wishlist.Items);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" customer ")]
    public void Invalid_owner_is_rejected(string customerId) =>
        Assert.ThrowsAny<ArgumentException>(() => Wishlist.Create(customerId));

    [Fact]
    public void Add_records_a_product_and_prevents_duplicates_without_changing_added_date()
    {
        var wishlist = Wishlist.Create("customer");
        var productId = Guid.NewGuid();

        Assert.Equal(AddProductStatus.Added, wishlist.AddProduct(productId, 1));
        var item = Assert.Single(wishlist.Items);
        Assert.Equal(wishlist.Id, item.WishlistId);
        Assert.Equal(productId, item.ProductId);
        Assert.Equal(DateTimeKind.Utc, item.AddedAt.Kind);
        Assert.True(item.AddedAt > wishlist.CreatedAt);
        Assert.True(wishlist.ContainsProduct(productId));
        Assert.Equal(AddProductStatus.AlreadySaved, wishlist.AddProduct(productId, 1));
        Assert.Same(item, Assert.Single(wishlist.Items));
        Assert.Equal(item.AddedAt, wishlist.UpdatedAt);
    }

    [Fact]
    public void Invalid_product_and_capacity_are_enforced()
    {
        var wishlist = Wishlist.Create("customer");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        Assert.Throws<ArgumentException>(() => wishlist.AddProduct(Guid.Empty, 1));
        Assert.Equal(AddProductStatus.Added, wishlist.AddProduct(first, 1));
        Assert.Equal(AddProductStatus.CapacityReached, wishlist.AddProduct(second, 1));
        Assert.True(wishlist.RemoveProduct(first));
        Assert.Equal(AddProductStatus.Added, wishlist.AddProduct(second, 1));
        Assert.Equal(second, Assert.Single(wishlist.Items).ProductId);
    }

    [Fact]
    public void Removing_a_missing_product_is_a_noop_and_clear_removes_only_contents()
    {
        var wishlist = Wishlist.Create("customer");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        wishlist.AddProduct(first, 2);
        wishlist.AddProduct(second, 2);
        Assert.True(wishlist.RemoveProduct(first));
        var updatedAt = wishlist.UpdatedAt;
        Assert.False(wishlist.RemoveProduct(first));
        Assert.Equal(updatedAt, wishlist.UpdatedAt);
        Assert.Equal(second, Assert.Single(wishlist.Items).ProductId);

        Assert.True(wishlist.Clear());
        Assert.Empty(wishlist.Items);
        Assert.Equal("customer", wishlist.CustomerId);
        Assert.True(wishlist.UpdatedAt > updatedAt);
        Assert.False(wishlist.Clear());
    }
}
