namespace NorthStar.Application.Cart.Queries;

public sealed record CartDto(Guid? Id, IReadOnlyList<CartItemDto> Items, decimal Total);

public sealed record CartItemDto(Guid Id, Guid ProductId, Guid? VariantId, string? ProductName, string? ProductImageUrl,
    int Quantity, decimal UnitPrice, decimal Subtotal, bool IsAvailable, string? VariantSize = null, string? VariantColor = null);
