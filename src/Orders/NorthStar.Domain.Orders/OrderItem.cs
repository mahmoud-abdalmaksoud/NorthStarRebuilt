using NorthStar.Domain.Orders.ValueObjects;

namespace NorthStar.Domain.Orders;

public sealed record OrderItemDraft(ProductSnapshot Product, Money UnitPrice, int Quantity);

/// <summary>
/// Immutable line item owned by an <see cref="Order"/> aggregate.
/// Captures a historical snapshot of product details, category, and unit price at order creation time.
/// </summary>
public sealed class OrderItem
{
    public const string UnitPriceFieldName = nameof(_unitPriceAmount);
    public const string LineTotalFieldName = nameof(_lineTotalAmount);

    private decimal _unitPriceAmount;
    private decimal _lineTotalAmount;

    private OrderItem()
    {
        ProductName = null!;
        ProductSku = null!;
    }

    internal OrderItem(
        OrderItemId id,
        OrderId orderId,
        ProductSnapshot product,
        Money unitPrice,
        int quantity)
    {
        ArgumentNullException.ThrowIfNull(product);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);

        var validatedUnitPrice = Money.From(unitPrice.Amount, unitPrice.Currency);
        var lineTotal = validatedUnitPrice * quantity;

        Id = OrderItemId.From(id.Value);
        OrderId = OrderId.From(orderId.Value);
        ProductId = product.ProductId;
        ProductVariantId = product.ProductVariantId;
        ProductName = product.ProductName;
        ProductSku = product.ProductSku;
        VariantSku = product.VariantSku;
        Size = product.Size;
        Color = product.Color;
        ImageUrl = product.ImageUrl;
        CategoryId = product.CategoryId;
        CategoryName = product.CategoryName;
        Currency = validatedUnitPrice.Currency;
        Quantity = quantity;
        _unitPriceAmount = validatedUnitPrice.Amount;
        _lineTotalAmount = lineTotal.Amount;
    }

    public OrderItemId Id { get; private set; }
    public OrderId OrderId { get; private set; }
    public Guid ProductId { get; private set; }
    public Guid? ProductVariantId { get; private set; }
    public string ProductName { get; private set; }
    public string ProductSku { get; private set; }
    public string? VariantSku { get; private set; }
    public string? Size { get; private set; }
    public string? Color { get; private set; }
    public string? ImageUrl { get; private set; }
    public Guid? CategoryId { get; private set; }
    public string? CategoryName { get; private set; }
    public Currency Currency { get; private set; }
    public int Quantity { get; private set; }

    public ProductSnapshot Product => ProductSnapshot.Create(
        ProductId, ProductVariantId, ProductName, ProductSku, VariantSku, Size, Color, ImageUrl, CategoryId, CategoryName);

    public Money UnitPrice => Money.From(_unitPriceAmount, Currency);
    public Money LineTotal => Money.From(_lineTotalAmount, Currency);
}
