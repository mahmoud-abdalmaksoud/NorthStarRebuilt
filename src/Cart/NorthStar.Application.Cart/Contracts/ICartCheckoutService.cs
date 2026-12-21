namespace NorthStar.Application.Cart.Contracts;

public sealed record CheckoutCartItem(Guid CartItemId, Guid ProductId, Guid? VariantId, int Quantity, decimal CachedUnitPrice);

public sealed record CheckoutCartSnapshot(Guid? CartId, IReadOnlyList<CheckoutCartItem> Items);

/// <summary>
/// Public contract allowing the Orders/Checkout workflow to read a customer's cart contents
/// and clear the cart upon successful order placement without accessing Cart's DbContext or repositories.
/// </summary>
public interface ICartCheckoutService
{
    Task<CheckoutCartSnapshot> GetCartSnapshotAsync(string userId, CancellationToken cancellationToken);
    Task<Result<bool>> ClearCartAsync(string userId, CancellationToken cancellationToken);
}
