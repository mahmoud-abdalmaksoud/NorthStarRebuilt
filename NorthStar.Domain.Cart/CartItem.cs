namespace NorthStar.Domain.Cart;

public sealed class CartItem
{
    private CartItem() { }

    internal CartItem(CartId cartId, Guid productId, Guid? variantId, int quantity, decimal unitPrice)
    {
        if (productId == Guid.Empty)
            throw new ArgumentException("A product ID cannot be empty.", nameof(productId));
        if (variantId == Guid.Empty)
            throw new ArgumentException("A variant ID cannot be empty.", nameof(variantId));

        Id = CartItemId.New();
        CartId = cartId;
        ProductId = productId;
        VariantId = variantId;
        Update(quantity, unitPrice);
    }

    public CartItemId Id { get; private set; }
    public CartId CartId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid? VariantId { get; private set; }
    public int Quantity { get; private set; }
    public decimal UnitPrice { get; private set; }
    public decimal Subtotal => Quantity * UnitPrice;

    internal void Update(int quantity, decimal unitPrice)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentOutOfRangeException.ThrowIfNegative(unitPrice);
        var roundedPrice = decimal.Round(unitPrice, 2, MidpointRounding.ToEven);
        if (roundedPrice > 9999999999999999.99m)
            throw new ArgumentOutOfRangeException(nameof(unitPrice), "The price exceeds the supported monetary precision.");

        Quantity = quantity;
        UnitPrice = roundedPrice;
    }
}
