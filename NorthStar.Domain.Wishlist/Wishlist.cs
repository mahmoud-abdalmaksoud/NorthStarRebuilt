namespace NorthStar.Domain.Wishlist;

public enum AddProductStatus { Added, AlreadySaved, CapacityReached }

public sealed class Wishlist
{
    public const int CustomerIdMaxLength = 128;
    private readonly List<WishlistItem> _items = [];

    private Wishlist() { }

    private Wishlist(string customerId)
    {
        Id = WishlistId.New();
        CustomerId = customerId;
        CreatedAt = DateTime.UtcNow;
    }

    public WishlistId Id { get; private set; }
    public string CustomerId { get; private set; } = null!;
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<WishlistItem> Items => _items.AsReadOnly();

    public static Wishlist Create(string customerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(customerId);
        if (customerId.Length > CustomerIdMaxLength || customerId != customerId.Trim())
            throw new ArgumentException("The customer ID is too long or contains surrounding whitespace.", nameof(customerId));

        return new(customerId);
    }

    public bool ContainsProduct(Guid productId) => _items.Exists(item => item.ProductId == productId);

    public AddProductStatus AddProduct(Guid productId, int maxItems)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxItems);

        if (ContainsProduct(productId))
            return AddProductStatus.AlreadySaved;
        if (_items.Count >= maxItems)
            return AddProductStatus.CapacityReached;

        var addedAt = NextChangeTime();
        _items.Add(new WishlistItem(Id, productId, addedAt));
        UpdatedAt = addedAt;
        return AddProductStatus.Added;
    }

    public bool RemoveProduct(Guid productId)
    {
        var item = _items.Find(item => item.ProductId == productId);
        if (item is null)
            return false;

        _items.Remove(item);
        UpdatedAt = NextChangeTime();
        return true;
    }

    public bool Clear()
    {
        if (_items.Count == 0)
            return false;

        _items.Clear();
        UpdatedAt = NextChangeTime();
        return true;
    }

    private DateTime NextChangeTime()
    {
        var now = DateTime.UtcNow;
        var previous = UpdatedAt ?? CreatedAt;
        return now > previous ? now : previous.AddTicks(1);
    }
}
