namespace NorthStar.Api.Cart.Contracts;

public sealed class AddCartItemRequest
{
    public required Guid ProductId { get; init; }
    public required int Quantity { get; init; }
    public Guid? VariantId { get; init; }
}

public sealed class UpdateCartItemRequest
{
    public required int Quantity { get; init; }
}
