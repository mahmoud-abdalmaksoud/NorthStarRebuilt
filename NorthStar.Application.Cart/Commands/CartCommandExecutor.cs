using NorthStar.Application.Cart.Abstractions;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Application.Cart.Commands;

public sealed class CartCommandExecutor(ICartRepository repository, ICartUnitOfWork unitOfWork)
{
    internal async Task<Result<CartMutationResult>> ExecuteAsync(string userId,
        Func<ShoppingCart?, Task<Result<CartMutationResult>>> change, CancellationToken cancellationToken)
    {
        var cart = await repository.GetForUpdateAsync(userId, cancellationToken);
        var result = await change(cart);
        if (!result.IsSuccess || result.Value.CartId is null)
            return result;

        return await unitOfWork.TrySaveChangesAsync(cancellationToken)
            ? result : Result<CartMutationResult>.Failure(CartErrors.Concurrency);
    }
}
