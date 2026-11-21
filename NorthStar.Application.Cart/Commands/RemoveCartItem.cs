using FluentValidation;
using MediatR;

namespace NorthStar.Application.Cart.Commands;

public sealed record RemoveCartItem(string UserId, Guid ItemId) : CartRequest<CartMutationResult>(UserId);

public sealed class RemoveCartItemValidator : CartRequestValidator<RemoveCartItem, CartMutationResult>
{
    public RemoveCartItemValidator() => RuleFor(request => request.ItemId).NotEmpty();
}

public sealed class RemoveCartItemHandler(CartCommandExecutor executor)
    : IRequestHandler<RemoveCartItem, Result<CartMutationResult>>
{
    public Task<Result<CartMutationResult>> Handle(RemoveCartItem request, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(request.UserId, cart =>
        {
            var item = cart?.Items.FirstOrDefault(item => item.Id.Value == request.ItemId);
            if (cart is null || item is null)
                return Task.FromResult(Result<CartMutationResult>.Failure(CartErrors.ItemNotFound));

            cart.RemoveItem(item.Id);
            return Task.FromResult(Result<CartMutationResult>.Success(new(cart.Id.Value, item.Id.Value)));
        }, cancellationToken);
}
