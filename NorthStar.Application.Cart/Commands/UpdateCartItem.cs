using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;

namespace NorthStar.Application.Cart.Commands;

public sealed record UpdateCartItem(string UserId, Guid ItemId, int Quantity)
    : CartRequest<CartMutationResult>(UserId);

public sealed class UpdateCartItemValidator : CartRequestValidator<UpdateCartItem, CartMutationResult>
{
    public UpdateCartItemValidator()
    {
        RuleFor(request => request.ItemId).NotEmpty();
        RuleFor(request => request.Quantity).GreaterThan(0);
    }
}

public sealed class UpdateCartItemHandler(
    CartCommandExecutor executor,
    ICartProductCatalog catalog,
    IInventoryAvailabilityService inventory,
    ILogger<UpdateCartItemHandler>? logger = null)
    : IRequestHandler<UpdateCartItem, Result<CartMutationResult>>
{
    private readonly ILogger<UpdateCartItemHandler> _logger = logger ?? NullLogger<UpdateCartItemHandler>.Instance;

    public async Task<Result<CartMutationResult>> Handle(UpdateCartItem request, CancellationToken cancellationToken)
    {
        Guid? productId = null;
        var result = await executor.ExecuteAsync(request.UserId, async cart =>
        {
            var item = cart?.Items.FirstOrDefault(item => item.Id.Value == request.ItemId);
            if (cart is null || item is null)
                return Result<CartMutationResult>.Failure(CartErrors.ItemNotFound);

            productId = item.ProductId;
            var products = await catalog.GetProductsAsync([item.ProductId], cancellationToken);
            if (!products.TryGetValue(item.ProductId, out var product))
                return Result<CartMutationResult>.Failure(CartErrors.ProductNotFound);

            var availability = await inventory.GetAvailabilityAsync([item.ProductId], cancellationToken);
            var selection = CartOffers.Select(product, item.VariantId, selectAutomatically: false, availability);
            if (!selection.IsSuccess)
                return Result<CartMutationResult>.Failure(selection.Errors);
            if (!CartOffers.IsAvailable(product.Id, selection.Value, request.Quantity, availability))
                return Result<CartMutationResult>.Failure(CartErrors.QuantityUnavailable);

            cart.UpdateQuantity(item.Id, request.Quantity, selection.Value.UnitPrice);
            return Result<CartMutationResult>.Success(new(cart.Id.Value, item.Id.Value));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Cart item quantity updated. CustomerId={CustomerId}, CartId={CartId}, CartItemId={CartItemId}, ProductId={ProductId}, Quantity={Quantity}",
                request.UserId, result.Value.CartId, request.ItemId, productId, request.Quantity);
        }
        else
        {
            _logger.LogWarning(
                "Update cart item failed. CustomerId={CustomerId}, CartItemId={CartItemId}, ProductId={ProductId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.UserId, request.ItemId, productId, request.Quantity,
                string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
