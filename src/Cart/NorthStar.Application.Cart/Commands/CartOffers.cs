using NorthStar.Application.Catalog.Contracts;
using NorthStar.Application.Inventory.Contracts;

namespace NorthStar.Application.Cart.Commands;

internal static class CartOffers
{
    internal static bool IsAvailable(Guid productId, CartProductOffer offer, int quantity,
        IReadOnlyDictionary<ProductStockKey, ProductStockAvailability> availability) =>
        offer.IsActive &&
        availability.TryGetValue(new ProductStockKey(productId, offer.VariantId), out var stock) &&
        stock.FulfillableAvailable >= quantity;

    internal static Result<CartProductOffer> Select(CartProduct product, Guid? variantId, bool selectAutomatically,
        IReadOnlyDictionary<ProductStockKey, ProductStockAvailability> availability)
    {
        if (!product.IsActive)
            return Result<CartProductOffer>.Failure(CartErrors.ProductUnavailable);

        if (!selectAutomatically || variantId is not null)
        {
            var offer = product.Offers.FirstOrDefault(offer => offer.VariantId == variantId);
            if (offer is null)
                return Result<CartProductOffer>.Failure(CartErrors.VariantNotFound);

            return offer.IsActive
                ? Result<CartProductOffer>.Success(offer)
                : Result<CartProductOffer>.Failure(CartErrors.ProductUnavailable);
        }

        var offers = product.Offers.Where(offer => IsAvailable(product.Id, offer, 1, availability)).Take(2).ToArray();
        return offers.Length switch
        {
            0 => Result<CartProductOffer>.Failure(CartErrors.ProductUnavailable),
            1 => Result<CartProductOffer>.Success(offers[0]),
            _ => Result<CartProductOffer>.Failure(CartErrors.VariantRequired)
        };
    }
}
