namespace NorthStar.Domain.Cart;

public sealed class Cart
{
    private readonly List<CartItem> _items = [];

    private Cart() { }

    private Cart(CartId id, string userId)
    {
        Id = id;
        UserId = userId;
        CreatedAt = DateTime.UtcNow;
    }

    public CartId Id { get; private set; }
    public string UserId { get; private set; } = null!;
    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }
    public IReadOnlyList<CartItem> Items => _items.AsReadOnly();
    public decimal Total => _items.Sum(item => item.Subtotal);

    public static Cart Create(string userId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userId);
        if (userId.Length > 128 || userId != userId.Trim())
            throw new ArgumentException("A cart user ID must be at most 128 characters with no surrounding whitespace.", nameof(userId));

        return new(CartId.New(), userId);
    }

    public CartItem AddProduct(Guid productId, Guid? variantId, int quantity, decimal unitPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var item = _items.Find(item => item.ProductId == productId);
        if (item is null)
        {
            item = new CartItem(Id, productId, variantId, quantity, unitPrice);
            _items.Add(item);
        }
        else
        {
            if (item.VariantId != variantId)
                throw new InvalidOperationException("The product is already in the cart with a different variant.");

            item.Update(checked(item.Quantity + quantity), unitPrice);
        }

        Touch();
        return item;
    }

    public void UpdateQuantity(CartItemId itemId, int quantity, decimal unitPrice)
    {
        FindItem(itemId).Update(quantity, unitPrice);
        Touch();
    }

    public void RemoveItem(CartItemId itemId)
    {
        _items.Remove(FindItem(itemId));
        Touch();
    }

    public void Clear()
    {
        _items.Clear();
        Touch();
    }

    private CartItem FindItem(CartItemId itemId) => _items.Find(item => item.Id == itemId)
        ?? throw new InvalidOperationException("The cart item does not exist.");

    private void Touch()
    {
        var now = DateTime.UtcNow;
        var previous = UpdatedAt ?? CreatedAt;
        UpdatedAt = now > previous ? now : previous.AddTicks(1);
    }
}
