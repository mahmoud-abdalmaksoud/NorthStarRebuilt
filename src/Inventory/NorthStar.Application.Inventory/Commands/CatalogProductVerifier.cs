using NorthStar.Application.Catalog.Contracts;

namespace NorthStar.Application.Inventory.Commands;

/// <summary>
/// Validates product and optional variant existence through Catalog's public contract without coupling to Catalog internals.
/// </summary>
public sealed class CatalogProductVerifier(ICartProductCatalog catalog)
{
    public async Task<Result<bool>> VerifyExistsAsync(Guid productId, Guid? productVariantId, CancellationToken cancellationToken)
    {
        var products = await catalog.GetProductsAsync([productId], cancellationToken);
        if (!products.TryGetValue(productId, out var product))
            return Result<bool>.Failure(InventoryErrors.ProductNotFound);

        var hasVariants = product.Offers.Any(offer => offer.VariantId is not null);
        if (productVariantId is null)
        {
            if (hasVariants)
                return Result<bool>.Failure(InventoryErrors.VariantRequired);

            return Result<bool>.Success(true);
        }

        var variantExists = product.Offers.Any(offer => offer.VariantId == productVariantId);
        return variantExists
            ? Result<bool>.Success(true)
            : Result<bool>.Failure(InventoryErrors.VariantNotFound);
    }
}
