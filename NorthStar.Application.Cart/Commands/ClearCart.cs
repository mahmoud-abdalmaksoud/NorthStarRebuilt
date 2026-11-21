using MediatR;

namespace NorthStar.Application.Cart.Commands;

public sealed record ClearCart(string UserId) : CartRequest<CartMutationResult>(UserId);

public sealed class ClearCartValidator : CartRequestValidator<ClearCart, CartMutationResult>;

public sealed class ClearCartHandler(CartCommandExecutor executor)
    : IRequestHandler<ClearCart, Result<CartMutationResult>>
{
    public Task<Result<CartMutationResult>> Handle(ClearCart request, CancellationToken cancellationToken) =>
        executor.ExecuteAsync(request.UserId, cart =>
        {
            cart?.Clear();
            return Task.FromResult(Result<CartMutationResult>.Success(new(cart?.Id.Value, null)));
        }, cancellationToken);
}
