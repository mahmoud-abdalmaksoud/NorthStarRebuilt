using MediatR;
using NorthStar.Application.Cart.Abstractions;
using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Application.Cart.Queries;

public sealed record GetCart(string UserId) : CartRequest<CartDto>(UserId);

public sealed class GetCartValidator : CartRequestValidator<GetCart, CartDto>;

public sealed class GetCartHandler(ICartRepository repository, ICartProductCatalog catalog)
    : IRequestHandler<GetCart, Result<CartDto>>
{
    public async Task<Result<CartDto>> Handle(GetCart request, CancellationToken cancellationToken)
    {
        var cart = await repository.GetAsync(request.UserId, cancellationToken);
        if (cart is null)
            return Result<CartDto>.Success(new(null, [], 0m));

        if (cart.Items.Count == 0)
            return Result<CartDto>.Success(new(cart.Id.Value, [], 0m));

        var products = await catalog.GetProductsAsync(cart.Items.Select(item => item.ProductId).ToArray(),
            cancellationToken);
        var items = cart.Items.OrderBy(item => item.Id.Value).Select(item =>
        {
            var product = products.GetValueOrDefault(item.ProductId);
            var offer = product?.Offers.FirstOrDefault(offer => offer.VariantId == item.VariantId);
            var unitPrice = offer?.UnitPrice ?? item.UnitPrice;
            var isAvailable = product is { IsActive: true } && offer?.IsAvailable(item.Quantity) == true;
            return new CartItemDto(item.Id.Value, item.ProductId, item.VariantId, product?.Name, product?.ImageUrl,
                item.Quantity, unitPrice, item.Quantity * unitPrice, isAvailable);
        }).ToArray();

        return Result<CartDto>.Success(new(cart.Id.Value, items, items.Sum(item => item.Subtotal)));
    }
}
