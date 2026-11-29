using MediatR;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Cart.Commands;

namespace NorthStar.Application.Cart.Contracts;

internal sealed class CartCheckoutService(ICartRepository repository, ISender sender) : ICartCheckoutService
{
    public async Task<CheckoutCartSnapshot> GetCartSnapshotAsync(string userId, CancellationToken cancellationToken)
    {
        var cart = await repository.GetAsync(userId, cancellationToken);
        if (cart is null || cart.Items.Count == 0)
            return new CheckoutCartSnapshot(cart?.Id.Value, []);

        var items = cart.Items
            .OrderBy(item => item.Id.Value)
            .Select(item => new CheckoutCartItem(item.Id.Value, item.ProductId, item.VariantId, item.Quantity, item.UnitPrice))
            .ToArray();

        return new CheckoutCartSnapshot(cart.Id.Value, items);
    }

    public async Task<Result<bool>> ClearCartAsync(string userId, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new ClearCart(userId), cancellationToken);
        return result.IsSuccess ? Result<bool>.Success(true) : Result<bool>.Failure(result.Errors);
    }
}
