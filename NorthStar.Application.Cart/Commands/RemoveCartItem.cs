using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NorthStar.Application.Cart.Commands;

public sealed record RemoveCartItem(string UserId, Guid ItemId) : CartRequest<CartMutationResult>(UserId);

public sealed class RemoveCartItemValidator : CartRequestValidator<RemoveCartItem, CartMutationResult>
{
    public RemoveCartItemValidator() => RuleFor(request => request.ItemId).NotEmpty();
}

public sealed class RemoveCartItemHandler(
    CartCommandExecutor executor,
    ILogger<RemoveCartItemHandler>? logger = null)
    : IRequestHandler<RemoveCartItem, Result<CartMutationResult>>
{
    private readonly ILogger<RemoveCartItemHandler> _logger = logger ?? NullLogger<RemoveCartItemHandler>.Instance;

    public async Task<Result<CartMutationResult>> Handle(RemoveCartItem request, CancellationToken cancellationToken)
    {
        Guid? productId = null;
        var result = await executor.ExecuteAsync(request.UserId, cart =>
        {
            var item = cart?.Items.FirstOrDefault(item => item.Id.Value == request.ItemId);
            if (cart is null || item is null)
                return Task.FromResult(Result<CartMutationResult>.Failure(CartErrors.ItemNotFound));

            productId = item.ProductId;
            cart.RemoveItem(item.Id);
            return Task.FromResult(Result<CartMutationResult>.Success(new(cart.Id.Value, item.Id.Value)));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Cart item removed. CustomerId={CustomerId}, CartId={CartId}, CartItemId={CartItemId}, ProductId={ProductId}",
                request.UserId, result.Value.CartId, request.ItemId, productId);
        }
        else
        {
            _logger.LogWarning(
                "Remove cart item failed. CustomerId={CustomerId}, CartItemId={CartItemId}, ErrorCodes={ErrorCodes}",
                request.UserId, request.ItemId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
