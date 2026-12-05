using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Cart.Abstractions;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Application.Cart.Commands;

public sealed class CartCommandExecutor(
    ICartRepository repository,
    ICartUnitOfWork unitOfWork,
    ILogger<CartCommandExecutor>? logger = null)
{
    private readonly ILogger<CartCommandExecutor> _logger = logger ?? NullLogger<CartCommandExecutor>.Instance;

    internal async Task<Result<CartMutationResult>> ExecuteAsync(string userId,
        Func<ShoppingCart?, Task<Result<CartMutationResult>>> change, CancellationToken cancellationToken)
    {
        var cart = await repository.GetForUpdateAsync(userId, cancellationToken);
        var result = await change(cart);
        if (!result.IsSuccess || result.Value.CartId is null)
            return result;

        if (await unitOfWork.TrySaveChangesAsync(cancellationToken))
            return result;

        _logger.LogWarning("Cart save failed due to concurrency conflict. CustomerId={CustomerId}, CartId={CartId}",
            userId, result.Value.CartId);
        return Result<CartMutationResult>.Failure(CartErrors.Concurrency);
    }
}
