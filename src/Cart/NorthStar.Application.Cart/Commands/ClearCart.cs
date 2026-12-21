using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace NorthStar.Application.Cart.Commands;

public sealed record ClearCart(string UserId) : CartRequest<CartMutationResult>(UserId);

public sealed class ClearCartValidator : CartRequestValidator<ClearCart, CartMutationResult>;

public sealed class ClearCartHandler(
    CartCommandExecutor executor,
    ILogger<ClearCartHandler>? logger = null)
    : IRequestHandler<ClearCart, Result<CartMutationResult>>
{
    private readonly ILogger<ClearCartHandler> _logger = logger ?? NullLogger<ClearCartHandler>.Instance;

    public async Task<Result<CartMutationResult>> Handle(ClearCart request, CancellationToken cancellationToken)
    {
        var result = await executor.ExecuteAsync(request.UserId, cart =>
        {
            cart?.Clear();
            return Task.FromResult(Result<CartMutationResult>.Success(new(cart?.Id.Value, null)));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation("Cart cleared. CustomerId={CustomerId}, CartId={CartId}",
                request.UserId, result.Value.CartId);
        }
        else
        {
            _logger.LogWarning("Clear cart failed. CustomerId={CustomerId}, ErrorCodes={ErrorCodes}",
                request.UserId, string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
