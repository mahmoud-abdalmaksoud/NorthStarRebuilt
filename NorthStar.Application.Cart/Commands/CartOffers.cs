using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Application.Cart.Commands;

internal static class CartOffers
{
    internal static Result<CartProductOffer> Select(CartProduct product, Guid? variantId, bool selectAutomatically)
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

        var offers = product.Offers.Where(offer => offer.IsAvailable(1)).Take(2).ToArray();
        return offers.Length switch
        {
            0 => Result<CartProductOffer>.Failure(CartErrors.ProductUnavailable),
            1 => Result<CartProductOffer>.Success(offers[0]),
            _ => Result<CartProductOffer>.Failure(CartErrors.VariantRequired)
        };
    }
}
