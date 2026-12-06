using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;
using ShoppingCart = NorthStar.Domain.Cart.Cart;

namespace NorthStar.Application.Cart.Commands;

public sealed record AddCartItem(string UserId, Guid ProductId, int Quantity, Guid? VariantId = null)
    : CartRequest<CartMutationResult>(UserId);

public sealed class AddCartItemValidator : CartRequestValidator<AddCartItem, CartMutationResult>
{
    public AddCartItemValidator()
    {
        RuleFor(request => request.ProductId).NotEmpty();
        RuleFor(request => request.VariantId).NotEqual(Guid.Empty);
        RuleFor(request => request.Quantity).GreaterThan(0);
    }
}

public sealed class AddCartItemHandler(
    CartCommandExecutor executor,
    ICartRepository repository,
    ICartProductCatalog catalog,
    IInventoryAvailabilityService inventory,
    ILogger<AddCartItemHandler>? logger = null)
    : IRequestHandler<AddCartItem, Result<CartMutationResult>>
{
    public const int MaxDistinctItems = 100;
    private readonly ILogger<AddCartItemHandler> _logger = logger ?? NullLogger<AddCartItemHandler>.Instance;

    public async Task<Result<CartMutationResult>> Handle(AddCartItem request, CancellationToken cancellationToken)
    {
        Guid? selectedVariantId = request.VariantId;
        var result = await executor.ExecuteAsync(request.UserId, async cart =>
        {
            var existing = cart?.Items.FirstOrDefault(item => item.ProductId == request.ProductId);
            if (existing is null && cart is not null && cart.Items.Count >= MaxDistinctItems)
                return Result<CartMutationResult>.Failure(CartErrors.CapacityReached(MaxDistinctItems));

            if (existing is not null && request.VariantId is not null && request.VariantId != existing.VariantId)
                return Result<CartMutationResult>.Failure(CartErrors.VariantConflict);

            var products = await catalog.GetProductsAsync([request.ProductId], cancellationToken);
            if (!products.TryGetValue(request.ProductId, out var product))
                return Result<CartMutationResult>.Failure(CartErrors.ProductNotFound);

            var availability = await inventory.GetAvailabilityAsync([request.ProductId], cancellationToken);
            var selection = CartOffers.Select(product, existing?.VariantId ?? request.VariantId,
                selectAutomatically: existing is null, availability);
            if (!selection.IsSuccess)
                return Result<CartMutationResult>.Failure(selection.Errors);

            var offer = selection.Value;
            selectedVariantId = offer.VariantId;
            var quantity = (long)(existing?.Quantity ?? 0) + request.Quantity;
            if (quantity > int.MaxValue || !CartOffers.IsAvailable(product.Id, offer, (int)quantity, availability))
                return Result<CartMutationResult>.Failure(CartErrors.QuantityUnavailable);

            var target = cart ?? ShoppingCart.Create(request.UserId);
            var item = target.AddProduct(product.Id, offer.VariantId, request.Quantity, offer.UnitPrice);
            if (cart is null)
                repository.Add(target);

            return Result<CartMutationResult>.Success(new(target.Id.Value, item.Id.Value));
        }, cancellationToken);

        if (result.IsSuccess)
        {
            _logger.LogInformation(
                "Cart item added. CustomerId={CustomerId}, CartId={CartId}, CartItemId={CartItemId}, ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}",
                request.UserId, result.Value.CartId, result.Value.ItemId, request.ProductId, selectedVariantId, request.Quantity);
        }
        else
        {
            _logger.LogWarning(
                "Add cart item failed. CustomerId={CustomerId}, ProductId={ProductId}, ProductVariantId={ProductVariantId}, Quantity={Quantity}, ErrorCodes={ErrorCodes}",
                request.UserId, request.ProductId, selectedVariantId, request.Quantity,
                string.Join(",", result.Errors.Select(e => e.Code)));
        }

        return result;
    }
}
