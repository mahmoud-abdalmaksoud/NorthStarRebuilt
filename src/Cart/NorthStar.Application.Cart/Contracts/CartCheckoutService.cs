using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Cart.Commands;

namespace NorthStar.Application.Cart.Contracts;

internal sealed class CartCheckoutService(
    ICartRepository repository,
    ISender sender,
    ILogger<CartCheckoutService>? logger = null) : ICartCheckoutService
{
    private readonly ILogger<CartCheckoutService> _logger = logger ?? NullLogger<CartCheckoutService>.Instance;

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
        if (result.IsSuccess)
        {
            _logger.LogInformation("Customer cart cleared after checkout. CustomerId={CustomerId}", userId);
            return Result<bool>.Success(true);
        }

        _logger.LogWarning("Failed to clear customer cart after checkout. CustomerId={CustomerId}, ErrorCodes={ErrorCodes}",
            userId, string.Join(",", result.Errors.Select(e => e.Code)));
        return Result<bool>.Failure(result.Errors);
    }
}
